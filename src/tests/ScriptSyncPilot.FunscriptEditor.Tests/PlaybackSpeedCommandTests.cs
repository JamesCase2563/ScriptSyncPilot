using System.Reflection;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.FunscriptEditor;
using ScriptSyncPilot.HandySync;
using MainForm = ScriptSyncPilot.FunscriptEditor.MainForm;
using HandyForm = ScriptSyncPilot.HandySync.MainForm;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class PlaybackSpeedCommandTests
{
    [STATestMethod]
    public void VideoTransportButtonsAreDistinctFromAttachAndFollowMpvPauseState()
    {
        using var form = new HandyForm();
        using var session = new MpvSession();
        var attach = (Button)GetPrivateField(form, "_attachMpvButton")!;
        var detach = (Button)GetPrivateField(form, "_detachMpvButton")!;
        var play = (Button)GetPrivateField(form, "_playVideoButton")!;
        var pause = (Button)GetPrivateField(form, "_pauseVideoButton")!;

        Assert.AreEqual("Attach", attach.Text);
        Assert.AreEqual("Detach", detach.Text);
        Assert.AreEqual("Play", play.Text);
        Assert.AreEqual("Pause", pause.Text);
        Assert.IsTrue(attach.Enabled);
        Assert.IsFalse(detach.Enabled);
        Assert.IsFalse(play.Enabled);
        Assert.IsFalse(pause.Enabled);

        form.SessionController.Mpv = session;
        form.SessionController.SetAttachmentObserved(true);
        form.SessionController.HandleMpvPauseChangedAsync(session).GetAwaiter().GetResult();
        Assert.IsTrue(detach.Enabled);
        Assert.IsTrue(play.Enabled);
        Assert.IsFalse(pause.Enabled);

        Observe(session, "pause", "false");
        form.SessionController.HandleMpvPauseChangedAsync(session).GetAwaiter().GetResult();
        Assert.IsFalse(play.Enabled);
        Assert.IsTrue(pause.Enabled);
    }

    [TestMethod]
    public void HsspSetup_StopsOnlyWhenReplacingSetupForTheSameClient()
    {
        using var client = new HandyApiClient("test-only");
        using var anotherClient = new HandyApiClient("test-only");

        Assert.IsFalse(HandySyncSessionController.ShouldStopDeviceOnDisconnect(null, client));
        Assert.IsTrue(HandySyncSessionController.ShouldStopDeviceOnDisconnect(client, client));
        Assert.IsFalse(HandySyncSessionController.ShouldStopDeviceOnDisconnect(anotherClient, client));
        Assert.IsFalse(HandySyncSessionController.ShouldStopDeviceOnDisconnect(null, client));
        Assert.IsTrue(HandySyncSessionController.ShouldStopDeviceOnDisconnect(client, client));
    }

    [STATestMethod]
    public void HandySync_SuspendsUnknownAndNonNormalRatesAndResumesAtCurrentPosition()
    {
        using var form = new HandyForm();
        using var session = new MpvSession();
        using var staleSession = new MpvSession();
        using var client = new HandyApiClient("test-only");
        using var handler = new RecordingHandyHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.invalid/") };
        var originalHttp = (HttpClient)GetPrivateField(client, "_http")!;
        originalHttp.Dispose();
        SetPrivateField(client, "_http", http);
        form.SessionController.Mpv = session;
        form.SessionController.ReplaceHandyClient(client);
        HandySyncTestSession.Ready(form.SessionController);
        ((DeviceSliderControl)GetPrivateField(form, "_offsetSlider")!).SetValues(350, 0);
        _ = form.Handle;

        Observe(session, "pause", "false");
        form.SessionController.HandleMpvPauseChangedAsync(session).GetAwaiter().GetResult();
        Assert.AreEqual("hssp/stop", handler.Paths.Last());

        foreach (var rate in new[] { "0.5", "2", "3" })
        {
            Observe(session, "speed", rate);
            InvokeHandySpeedUpdate(form, session);
            Assert.AreEqual("hssp/stop", handler.Paths.Last());
            var count = handler.Paths.Count;
            form.SessionController.HandleMpvPositionChangedAsync(session, 10.0).GetAwaiter().GetResult();
            form.SessionController.SynchronizePlaybackAsync().GetAwaiter().GetResult();
            Assert.AreEqual(count, handler.Paths.Count);
        }

        Observe(session, "time-pos", "42");
        Observe(session, "speed", "1");
        InvokeHandySpeedUpdate(form, session);
        Assert.AreEqual("hssp/play", handler.Paths.Last());
        using var body = JsonDocument.Parse(handler.Bodies.Last()!);
        Assert.AreEqual(1.0, body.RootElement.GetProperty("playback_rate").GetDouble());
        Assert.AreEqual(42000L, body.RootElement.GetProperty("start_time").GetInt64());

        Observe(session, "pause", "true");
        InvokeHandySpeedUpdate(form, session);
        Assert.AreEqual("hssp/stop", handler.Paths.Last());
        var beforeStaleUpdate = handler.Paths.Count;
        InvokeHandySpeedUpdate(form, staleSession);
        Assert.AreEqual(beforeStaleUpdate, handler.Paths.Count);

        handler.RejectStops = true;
        Observe(session, "speed", "0.5");
        InvokeHandySpeedUpdate(form, session);
        Assert.AreEqual("Device stop failed: pause mpv and disconnect Handy",
            ((Label)GetPrivateField(form, "_status")!).Text);
    }

    [STATestMethod]
    public void HandySync_QueuedSeekRechecksRateBeforeStartingDevice()
    {
        using var form = new HandyForm();
        using var session = new MpvSession();
        using var client = new HandyApiClient("test-only");
        using var handler = new RecordingHandyHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.invalid/") };
        ((HttpClient)GetPrivateField(client, "_http")!).Dispose();
        SetPrivateField(client, "_http", http);
        form.SessionController.Mpv = session;
        form.SessionController.ReplaceHandyClient(client);
        HandySyncTestSession.Ready(form.SessionController);
        Observe(session, "pause", "false");
        Observe(session, "speed", "1");
        var gate = form.SessionController.DeviceCommandGate;
        gate.Wait();
        var seek = form.SessionController.HandleMpvPositionChangedAsync(session, 100.0);
        Assert.IsFalse(seek.IsCompleted);
        Observe(session, "speed", "0.5");
        gate.Release();
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (!seek.IsCompleted && wait.Elapsed < TimeSpan.FromSeconds(5))
            Application.DoEvents();
        Assert.IsTrue(seek.IsCompleted, "Queued seek did not complete after releasing the device gate.");
        seek.GetAwaiter().GetResult();
        Assert.AreEqual(0, handler.Paths.Count);
    }

    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private static object? GetPrivateField(object target, string name)
    {
        var field = target.GetType().GetField(name, PrivateInstance);
        if (field is not null) return field.GetValue(target);
        return target.GetType().GetProperty(name, PrivateInstance)?.GetValue(target);
    }

    private static void SetPrivateField(object target, string name, object? value)
    {
        var field = target.GetType().GetField(name, PrivateInstance);
        if (field is not null) { field.SetValue(target, value); return; }
        target.GetType().GetProperty(name, PrivateInstance)?.SetValue(target, value);
    }

    private static void InvokeHandySpeedUpdate(HandyForm form, MpvSession session)
    {
        form.SessionController.HandleMpvSpeedChangedAsync(session).GetAwaiter().GetResult();
        Application.DoEvents();
    }

    private static void Observe(IEditorPlaybackAdapter adapter, string property, string value) =>
        typeof(MpvSession).GetMethod("HandleLine", PrivateInstance)!.Invoke(
            typeof(MpvPlaybackAdapter).GetField("_session", PrivateInstance)!.GetValue(adapter),
            new object[] { $"{{\"event\":\"property-change\",\"name\":\"{property}\",\"data\":{value}}}" });

    private static void Observe(MpvSession session, string property, string value) =>
        typeof(MpvSession).GetMethod("HandleLine", PrivateInstance)!.Invoke(session,
            new object[] { $"{{\"event\":\"property-change\",\"name\":\"{property}\",\"data\":{value}}}" });

    private static void PumpUntil(Func<bool> condition)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        Assert.IsTrue(condition(), "The UI did not render the expected playback state before timeout.");
    }

    private sealed class RecordingHandyHandler : HttpMessageHandler
    {
        public List<string> Paths { get; } = new();
        public List<string?> Bodies { get; } = new();
        public bool RejectStops { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath.TrimStart('/'));
            Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(RejectStops && Paths.Last() == "hssp/stop"
                ? System.Net.HttpStatusCode.ServiceUnavailable : System.Net.HttpStatusCode.OK);
        }
    }

    [STATestMethod]
    public void SpeedObservation_RoundsStoredValueBeforeSpinnerStep()
    {
        using var pipe = new MpvTestPipe();
        using var form = new MainForm();
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        var editorSession = (EditorSession)typeof(MainForm).GetField("_session", privateInstance)!.GetValue(form)!;
        var speedInput = (NumericUpDown)typeof(MainForm).GetField("_speedInput", privateInstance)!.GetValue(form)!;
        var wheelFilter = (IMessageFilter)typeof(MainForm).GetField("_wheelFilter", privateInstance)!.GetValue(form)!;
        try
        {
            _ = form.Handle;
            Assert.IsTrue(editorSession.Dispatch(new AttachPlaybackCommand(pipe.PipePath,
                editorSession.State.Playback.Generation)));
            PumpUntil(() => editorSession.State.Playback.IsConnected);
            pipe.SendPropertyAsync("speed", 1.234).GetAwaiter().GetResult();
            PumpUntil(() => editorSession.State.Playback.Speed == 1.234 && speedInput.Value == 1.23m);

            Assert.AreEqual(1.23m, speedInput.Value);
            speedInput.UpButton();
            Assert.AreEqual(1.28m, speedInput.Value);

            editorSession.PublishState();
            PumpUntil(() => speedInput.Value == 1.28m);
            speedInput.UpButton();
            Assert.AreEqual(1.33m, speedInput.Value,
                "An unrelated state publication must preserve the spinner's pending speed target.");
        }
        finally
        {
            editorSession.Dispatch(new DetachPlaybackCommand(editorSession.State.Playback.Generation));
            Application.RemoveMessageFilter(wheelFilter);
        }
    }

    [TestMethod]
    public void KeyboardSpeedStep_UsesRoundedIncrementAndConfiguredBounds()
    {
        Assert.IsTrue(EditorPlaybackWorkflow.TryCalculateKeyboardSpeed(1.234m, 1, 0.05m, 0.10m, 5.00m, 2, out var up));
        Assert.AreEqual(1.28m, up);

        Assert.IsTrue(EditorPlaybackWorkflow.TryCalculateKeyboardSpeed(1.234m, -1, 0.05m, 0.10m, 5.00m, 2, out var down));
        Assert.AreEqual(1.18m, down);

        Assert.IsTrue(EditorPlaybackWorkflow.TryCalculateKeyboardSpeed(4.99m, 1, 0.05m, 0.10m, 5.00m, 2, out var maximum));
        Assert.AreEqual(5.00m, maximum);
        Assert.IsFalse(EditorPlaybackWorkflow.TryCalculateKeyboardSpeed(5.00m, 1, 0.05m, 0.10m, 5.00m, 2, out _));

        Assert.IsTrue(EditorPlaybackWorkflow.TryCalculateKeyboardSpeed(0.11m, -1, 0.05m, 0.10m, 5.00m, 2, out var minimum));
        Assert.AreEqual(0.10m, minimum);
        Assert.IsFalse(EditorPlaybackWorkflow.TryCalculateKeyboardSpeed(0.10m, -1, 0.05m, 0.10m, 5.00m, 2, out _));
    }

    [TestMethod]
    public void KeyboardSpeedStep_CanAccumulateAgainstLatestPendingTarget()
    {
        Assert.IsTrue(EditorPlaybackWorkflow.TryCalculateKeyboardSpeed(1.00m, 1, 0.05m, 0.10m, 5.00m, 2, out var first));
        Assert.IsTrue(EditorPlaybackWorkflow.TryCalculateKeyboardSpeed(first, 1, 0.05m, 0.10m, 5.00m, 2, out var second));
        Assert.IsTrue(EditorPlaybackWorkflow.TryCalculateKeyboardSpeed(second, 1, 0.05m, 0.10m, 5.00m, 2, out var third));
        Assert.AreEqual(1.15m, third);
    }

    [TestMethod]
    public void KeypadSpeedMapping_CoversWholeFractionalAndLimitBehavior()
    {
        Assert.IsTrue(EditorPlaybackWorkflow.TryMapKeypadSpeed(3, true, 0.10m, 5.00m, 2, out var whole));
        Assert.AreEqual(3.00m, whole);
        Assert.IsFalse(EditorPlaybackWorkflow.TryMapKeypadSpeed(0, true, 0.10m, 5.00m, 2, out _));
        Assert.IsFalse(EditorPlaybackWorkflow.TryMapKeypadSpeed(6, true, 0.10m, 5.00m, 2, out _));

        Assert.IsTrue(EditorPlaybackWorkflow.TryMapKeypadSpeed(2, false, 0.10m, 5.00m, 2, out var fraction));
        Assert.AreEqual(0.20m, fraction);
        Assert.IsTrue(EditorPlaybackWorkflow.TryMapKeypadSpeed(0, false, 0.10m, 5.00m, 2, out var reset));
        Assert.AreEqual(1.00m, reset);
    }

}
