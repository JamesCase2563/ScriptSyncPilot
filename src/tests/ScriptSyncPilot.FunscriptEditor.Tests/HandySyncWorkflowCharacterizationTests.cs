using System.Diagnostics;
using System.Net;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.HandySync;
using HandyForm = ScriptSyncPilot.HandySync.MainForm;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncWorkflowCharacterizationTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OfflineSlidersRemainEditableAndUpdateSharedValuesWithoutDeviceWork(bool minimal)
    {
        var settings = new AppSettings { DeviceOffsetMs = 140, StrokeMinPercent = 20, StrokeMaxPercent = 80 };
        using var form = new HandyForm(settings, _ => throw new AssertFailedException("Offline edits must not create a client."), _ => { });
        form.Show();
        if (minimal) form.EnterMinimalMode();
        Control surface = minimal ? form.MinimalView! : form;
        var sliders = Descendants(surface).OfType<DeviceSliderControl>().ToArray();
        var offset = sliders.Single(slider => !slider.IsRange);
        var stroke = sliders.Single(slider => slider.IsRange);
        Assert.IsTrue(offset.Enabled);
        Assert.IsTrue(stroke.Enabled);
        Assert.IsTrue(form.SessionController.State.Current.CanEditOffset);
        Assert.IsTrue(form.SessionController.State.Current.CanEditStroke);

        Press(offset, Keys.Right);
        Press(stroke, Keys.Up);
        Application.DoEvents();

        Assert.AreEqual(150, settings.DeviceOffsetMs);
        Assert.AreEqual(21, settings.StrokeMinPercent);
        Assert.AreEqual(80, settings.StrokeMaxPercent);
        Assert.AreEqual(150, form.SessionController.State.Current.OffsetMilliseconds);
        Assert.AreEqual(21, form.SessionController.State.Current.StrokeMinimumPercent);
        Assert.AreEqual(150, Field<DeviceSliderControl>(form, "_offsetSlider").LowerValue);
        Assert.AreEqual(21, Field<DeviceSliderControl>(form, "_strokeSlider").LowerValue);
        Assert.IsNull(form.SessionController.Handy);
        Assert.IsNull(form.SessionController.OffsetWriteCts);
        Assert.IsNull(form.SessionController.StrokeWriteCts);
    }

    [STATestMethod]
    public void PendingDisconnectDisablesBothViewsUntilTeardownCompletes()
    {
        using var device = new ProbeHandler(_ => Json("{\"result\":{}}"));
        using var client = new HandyApiClient("synthetic-key", device, new Uri("https://example.invalid/api/"));
        using var form = new HandyForm(new AppSettings(), _ => throw new AssertFailedException("No new client expected."),
            _ => { }, disconnectDrainTimeout: TimeSpan.FromMilliseconds(20));
        form.Show();
        form.EnterMinimalMode();
        form.SessionController.ReplaceHandyClient(client);
        form.SessionController.SetControlAvailability(false, false);
        form.SessionController.DeviceCommandGate.Wait();
        try
        {
            var disconnect = form.SessionController.DisconnectHandyAsync();
            PumpUntil(() => disconnect.IsCompleted);
            disconnect.GetAwaiter().GetResult();
            Application.DoEvents();

            Assert.IsTrue(form.SessionController.HandyDisconnecting);
            Assert.IsFalse(Field<DeviceSliderControl>(form, "_offsetSlider").Enabled);
            Assert.IsFalse(Field<DeviceSliderControl>(form, "_strokeSlider").Enabled);
            Assert.IsFalse(form.SessionController.State.Current.CanEditOffset);
            Assert.IsFalse(form.SessionController.State.Current.CanEditStroke);
            Assert.IsFalse(form.SessionController.State.Current.CanToggleConnection);
            Assert.IsTrue(Descendants(form.MinimalView!).OfType<DeviceSliderControl>().All(slider => !slider.Enabled));
        }
        finally
        {
            form.SessionController.DeviceCommandGate.Release();
            PumpUntil(() => !form.SessionController.HandyDisconnecting
                && Descendants(form.MinimalView!).OfType<DeviceSliderControl>().All(slider => slider.Enabled));
        }

        Application.DoEvents();
        Assert.IsTrue(form.SessionController.State.Current.CanEditOffset);
        Assert.IsTrue(form.SessionController.State.Current.CanEditStroke);
        Assert.IsTrue(Descendants(form.MinimalView!).OfType<DeviceSliderControl>().All(slider => slider.Enabled));
        Assert.AreEqual(0, device.Paths.Count);
    }

    [STATestMethod]
    [DataRow("missing")]
    [DataRow("empty")]
    [DataRow("malformed")]
    public void RejectedSelectionPreservesScriptPathAndRevision(string failure)
    {
        WithScripts((original, candidate) =>
        {
            using var form = CreateForm();
            _ = form.Handle;
            form.OpenDroppedScript(original);
            var selected = form.SessionController.SelectedScript;
            if (failure == "missing") File.Delete(candidate);
            else File.WriteAllText(candidate, failure == "empty" ? "{\"actions\":[]}" : "not JSON");

            form.OpenDroppedScript(candidate);
            Application.DoEvents();

            Assert.AreSame(selected, form.SessionController.SelectedScript);
            Assert.AreEqual(original, Field<TextBox>(form, "_scriptPathBox").Text);
            Assert.AreEqual(1L, form.SessionController.ScriptVersion);
            StringAssert.Contains(Field<TextBox>(form, "_log").Text, "Could not load script.");
        });
    }

    [STATestMethod]
    public void ClearingSavedConnectionInputRejectsConnectWithoutFallingBackToSavedKey()
    {
        var settings = new AppSettings();
        settings.AddConnectionKey("First", "synthetic-saved");
        var creates = 0;
        using var form = new HandyForm(settings, _ =>
        {
            creates++;
            throw new AssertFailedException("An empty edited key must not connect.");
        }, _ => { });
        _ = form.Handle;
        Assert.AreEqual("synthetic-saved", Field<TextBox>(form, "_connectionKeyBox").Text);
        Field<TextBox>(form, "_connectionKeyBox").Text = "   ";

        var connect = form.SessionController.ConnectHandyAsync(form.ConnectionKeyInput);
        PumpUntil(() => connect.IsCompleted);
        connect.GetAwaiter().GetResult();
        Application.DoEvents();

        Assert.AreEqual(0, creates);
        Assert.AreEqual("Connection key required", Field<Label>(form, "_status").Text);
        Assert.IsTrue(Field<Button>(form, "_connectButton").Enabled);
        Assert.AreEqual("synthetic-saved", settings.GetFirstConnectionKey());
    }

    [STATestMethod]
    [DataRow("upload")]
    [DataRow("setup")]
    public void FailedReplacementKeepsNewSelectionButDisconnectsAndClearsReadiness(string failure)
    {
        WithScripts((original, candidate) =>
        {
            using var device = new ProbeHandler(request => request.RequestUri!.AbsolutePath == "/api/hssp/setup" && failure == "setup"
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Json("{\"result\":{}}"));
            using var hosting = new ProbeHandler(_ => failure == "upload"
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Json("{\"url\":\"https://example.invalid/script.csv\"}"));
            using var client = new HandyApiClient("synthetic-key", device, new Uri("https://example.invalid/api/"), hosting);
            using var form = CreateForm();
            _ = form.Handle;
            form.OpenDroppedScript(original);
            var previous = form.SessionController.SelectedScript;
            form.SessionController.ReplaceHandyClient(client);
            form.SessionController.InstalledScriptClient = client;
            form.SessionController.InstalledScriptVersion = form.SessionController.ScriptVersion;
            HandySyncTestSession.Ready(form.SessionController);

            form.OpenDroppedScript(candidate);
            PumpUntil(() => form.SessionController.Handy is null && !form.SessionController.HandyDisconnecting);
            Application.DoEvents();

            Assert.AreNotSame(previous, form.SessionController.SelectedScript);
            Assert.AreEqual(candidate, Field<TextBox>(form, "_scriptPathBox").Text);
            Assert.AreEqual(2L, form.SessionController.ScriptVersion);
            Assert.IsFalse(form.SessionController.PlaybackReady);
            Assert.IsNull(form.SessionController.InstalledScriptClient);
            Assert.AreEqual(-1L, form.SessionController.InstalledScriptVersion);
            Assert.IsFalse(form.SessionController.State.Current.IsConnected);
            Assert.IsTrue(Field<Button>(form, "_connectButton").Enabled);
            StringAssert.Contains(Field<TextBox>(form, "_log").Text, "Could not push new script to device:");
            Assert.IsFalse(device.Paths.Contains("/api/hssp/play"));
            Assert.AreEqual(failure == "setup" ? 1 : 0, device.Paths.Count(path => path == "/api/hssp/setup"));
        });
    }

    [STATestMethod]
    [DataRow("missing", false)]
    [DataRow("invalid", false)]
    [DataRow("missing", true)]
    [DataRow("invalid", true)]
    public void UnloadedStartupPathSurvivesRenderingAndSaveUntilASelectionIsAccepted(string failure, bool replace)
    {
        WithScripts((original, candidate) =>
        {
            if (failure == "missing") File.Delete(original);
            else File.WriteAllText(original, "not JSON");
            var settings = new AppSettings { LastScriptPath = original };
            string? savedPath = null;
            using var form = new HandyForm(settings, _ => throw new AssertFailedException("No client expected."),
                value => savedPath = value.LastScriptPath, error => Assert.Fail(error));
            form.Show();
            form.SessionController.SetStatus("Unrelated status update");
            form.SessionController.AcceptOffset(120);
            Application.DoEvents();
            Assert.IsFalse(form.SessionController.State.Current.HasScript);
            Assert.AreEqual(original, Field<TextBox>(form, "_scriptPathBox").Text);
            if (replace) form.OpenDroppedScript(candidate);
            var expected = replace ? candidate : original;
            Assert.AreEqual(expected, Field<TextBox>(form, "_scriptPathBox").Text);
            form.Close();
            PumpUntil(() => form.IsDisposed && form.SessionController.DisposalCompleted.IsCompleted);
            form.SessionController.DisposalCompleted.GetAwaiter().GetResult();
            Assert.AreEqual(expected, savedPath);
            Assert.AreEqual(expected, settings.LastScriptPath);
        });
    }

    [STATestMethod]
    public void SaveFailureLeavesConnectedSessionAndTimersAliveThenRetryStopsAndClosesOnce()
    {
        using var device = new ProbeHandler(_ => Json("{\"result\":{}}"));
        using var client = new HandyApiClient("synthetic-key", device, new Uri("https://example.invalid/api/"));
        var attempts = 0;
        var errors = 0;
        var settings = new AppSettings();
        using var form = new HandyForm(settings, _ => throw new AssertFailedException("No new client expected."),
            _ => { if (++attempts == 1) throw new SettingsException("Synthetic safe save failure."); }, _ => errors++);
        form.Show();
        form.SessionController.ReplaceHandyClient(client);
        form.SessionController.InstalledScriptClient = client;
        HandySyncTestSession.Ready(form.SessionController);
        form.SessionController.SyncTimer.Start();
        form.SessionController.DevicePollTimer.Start();
        Field<TextBox>(form, "_connectionKeyBox").Text = "  synthetic-edited  ";
        Field<TextBox>(form, "_mpvPipeBox").Text = "edited-pipe";
        form.SessionController.SetOffset(170);

        form.Close();

        Assert.AreEqual(1, attempts);
        Assert.AreEqual(1, errors);
        Assert.IsFalse(form.IsDisposed);
        Assert.IsFalse(form.SessionController.IsClosing);
        Assert.IsFalse(form.SessionController.LifetimeCts.IsCancellationRequested);
        Assert.AreSame(client, form.SessionController.Handy);
        Assert.IsTrue(form.SessionController.PlaybackReady);
        Assert.IsTrue(form.SessionController.SyncTimer.Enabled);
        Assert.IsTrue(form.SessionController.DevicePollTimer.Enabled);
        Assert.AreEqual(0, device.Paths.Count);
        Assert.AreEqual("  synthetic-edited  ", settings.ConnectionKey);
        Assert.AreEqual("edited-pipe", settings.MpvIpcPipe);
        Assert.AreEqual(170, settings.DeviceOffsetMs);

        form.Close();
        PumpUntil(() => form.IsDisposed && form.SessionController.DisposalCompleted.IsCompleted);
        form.SessionController.DisposalCompleted.GetAwaiter().GetResult();
        Assert.AreEqual(2, attempts);
        Assert.AreEqual(1, errors);
        Assert.AreEqual(1, device.Paths.Count(path => path == "/api/hssp/stop"));
    }

    private static HandyForm CreateForm() => new(new AppSettings(),
        _ => throw new AssertFailedException("No client expected."), _ => { });

    private static void WithScripts(Action<string, string> action)
    {
        var original = Path.Combine(Path.GetTempPath(), $"HandySync-characterization-{Guid.NewGuid():N}.funscript");
        var candidate = original + ".json";
        try
        {
            File.WriteAllText(original, "{\"actions\":[{\"at\":0,\"pos\":10},{\"at\":1000,\"pos\":90}]}");
            File.WriteAllText(candidate, "{\"actions\":[{\"at\":0,\"pos\":20},{\"at\":1000,\"pos\":80}]}");
            action(original, candidate);
        }
        finally { File.Delete(original); File.Delete(candidate); }
    }

    private static void PumpUntil(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        Assert.IsTrue(condition(), "Characterization did not finish within its time bound.");
    }

    private static void Press(Control control, Keys key) => typeof(Control).GetMethod("OnKeyDown", PrivateInstance)!
        .Invoke(control, [new KeyEventArgs(key)]);
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, PrivateInstance)!.GetValue(target)!;
    private static void SetField(object target, string name, object value) => target.GetType().GetField(name, PrivateInstance)!.SetValue(target, value);
    private static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(Descendants(child)));
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private sealed class ProbeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(respond(request));
        }
    }
}
