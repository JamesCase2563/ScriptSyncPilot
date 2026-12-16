using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;
using HandyForm = ScriptSyncPilot.HandySync.MainForm;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncConnectionInputTests
{
    [DataTestMethod]
    [DataRow("")]
    [DataRow(" \t\r\n")]
    public void BlankExplicitKeyRejectsConnectionWithoutUsingSavedCredentials(string key) => Task.Run(async () =>
    {
        var host = new Host();
        using var controller = new HandySyncSessionController(host, new(),
            _ => throw new AssertFailedException("Blank input must not reach the client factory."));
        controller.SelectScript(new Funscript(), "selected");
        Assert.IsFalse(await controller.ConnectHandyAsync(key));
        Assert.AreEqual("Connection key required", controller.State.Current.Status);
        Assert.AreEqual("Cannot connect to Handy: enter a connection key first.", host.Messages.Single());
        Assert.IsFalse(controller.State.Current.ToString().Contains(host.Settings.ConnectionKey, StringComparison.Ordinal));
        Assert.IsTrue(controller.State.Current.CanConnect);
        Assert.IsNull(controller.Handy);
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow("")]
    [DataRow(" \t\r\n")]
    public void BlankExplicitPipeRejectsAttachmentWithoutUsingSavedPipe(string pipe) => Task.Run(async () =>
    {
        var host = new Host();
        using var controller = new HandySyncSessionController(host, new(), _ => throw new AssertFailedException("No Handy client expected."));
        controller.SelectScript(new Funscript(), "selected");
        await controller.AttachMpvAsync(host, pipe);
        Assert.AreEqual("mpv attach failed; see log", controller.State.Current.Status);
        Assert.AreEqual("Could not attach to mpv; check that it is running and the configured IPC pipe is available.", host.Messages.Single());
        Assert.IsNull(controller.Mpv);
        Assert.IsTrue(controller.State.Current.CanAttach);
        Assert.AreEqual(1, controller.SessionTransitionGate.CurrentCount);
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void DeferredConnectionWorkflowReceivesTheCapturedTrimmedKey() => Task.Run(async () =>
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? supplied = null;
        var host = new Host();
        using var handler = new DisconnectedHandler(release.Task);
        using var controller = new HandySyncSessionController(host, new(), key =>
        {
            supplied = key;
            return new HandyApiClient(key, handler);
        });
        controller.SelectScript(new Funscript(), "selected");
        var input = "  synthetic-at-admission  ";
        var connect = controller.ConnectHandyAsync(input);
        input = "synthetic-later-edit";
        host.Settings.ConnectionKey = "synthetic-later-saved-key";
        Assert.IsFalse(await controller.ConnectHandyAsync(input), "A pending connection must reject another admission.");
        release.TrySetResult();
        Assert.IsFalse(await connect.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.IsNotNull(supplied);
        Assert.AreEqual("synthetic-at-admission", supplied);
        Assert.IsTrue(host.Messages.All(message => !message.Contains(supplied, StringComparison.Ordinal)));
        Assert.IsFalse(controller.State.Current.ToString().Contains(supplied, StringComparison.Ordinal));
    }).GetAwaiter().GetResult();

    [STATestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void BothFormsCaptureEditedKeyBeforeAdmissionRendering(bool minimal, bool blank)
    {
        using var handler = new DisconnectedHandler();
        string? supplied = null;
        using var main = new HandyForm(new AppSettings { ConnectionKey = "synthetic-saved-key" }, key =>
        {
            supplied = key;
            return new HandyApiClient(key, handler, new Uri("https://example.invalid/api/"));
        }, _ => { });
        main.Show();
        main.SessionController.SelectScript(new Funscript(), "selected");
        if (minimal) main.EnterMinimalMode();
        var input = Field<TextBox>(main, "_connectionKeyBox");
        input.Text = blank ? " \t " : "  synthetic-current-edit  ";
        var editedDuringAdmission = false;
        main.SessionController.State.Changed += state =>
        {
            if (editedDuringAdmission || state.ConnectionPhase != HandySyncConnectionPhase.Connecting) return;
            editedDuringAdmission = true;
            input.Text = "synthetic-after-admission";
        };
        var button = minimal ? Field<Button>(main.MinimalView!, "_connected") : Field<Button>(main, "_connectButton");
        button.PerformClick();
        PumpUntil(() => editedDuringAdmission && main.SessionController.State.Current.ConnectionPhase == HandySyncConnectionPhase.Disconnected);
        Assert.AreEqual(blank ? null : "synthetic-current-edit", supplied);
        if (blank) Assert.AreEqual("Connection key required", main.SessionController.State.Current.Status);
        var log = Field<TextBox>(main, "_log").Text;
        foreach (var secret in new[] { "synthetic-saved-key", "synthetic-current-edit", "synthetic-after-admission" })
        {
            Assert.IsFalse(log.Contains(secret, StringComparison.Ordinal));
            Assert.IsFalse(main.SessionController.State.Current.ToString().Contains(secret, StringComparison.Ordinal));
        }
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BothFormsCaptureEditedPipeBeforeWaitingForTransitionGate(bool minimal)
    {
        var pipe = $"ssp-input-capture-{Guid.NewGuid():N}";
        using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var player = Task.Run(async () =>
        {
            try
            {
                await server.WaitForConnectionAsync(stop.Token);
                var buffer = new byte[1024];
                while (await server.ReadAsync(buffer, stop.Token) > 0) { }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        });
        using var main = new HandyForm(new AppSettings { MpvIpcPipe = "synthetic-saved-pipe" },
            _ => throw new AssertFailedException("No Handy connection expected."), _ => { });
        var gateHeld = false;
        try
        {
            main.Show();
            main.SessionController.SelectScript(new Funscript(), "selected");
            if (minimal) main.EnterMinimalMode();
            var input = Field<TextBox>(main, "_mpvPipeBox");
            input.Text = $"  {pipe}  ";
            Assert.IsTrue(main.SessionController.SessionTransitionGate.Wait(0));
            gateHeld = true;
            var button = minimal ? Field<Button>(main.MinimalView!, "_attached") : Field<Button>(main, "_attachMpvButton");
            button.PerformClick();
            Assert.IsFalse(main.SessionController.State.Current.CanAttach);
            input.Text = "synthetic-after-admission-pipe";
            main.SessionController.SessionTransitionGate.Release();
            gateHeld = false;
            PumpUntil(() => main.SessionController.State.Current.IsAttached);
            Assert.IsTrue(server.IsConnected, "The command must connect to the captured edited pipe.");
            Assert.AreEqual("synthetic-after-admission-pipe", input.Text);
            Assert.IsFalse(Field<TextBox>(main, "_log").Text.Contains(pipe, StringComparison.Ordinal));
            Assert.IsFalse(main.SessionController.State.Current.ToString().Contains(pipe, StringComparison.Ordinal));
        }
        finally
        {
            if (gateHeld) main.SessionController.SessionTransitionGate.Release();
            main.Dispose();
            stop.Cancel();
            server.Dispose();
            PumpUntil(() => player.IsCompleted);
            player.GetAwaiter().GetResult();
        }
    }

    private static T Field<T>(object target, string name) => (T)target.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static void PumpUntil(Func<bool> done)
    {
        var timer = Stopwatch.StartNew();
        while (!done() && timer.Elapsed < TimeSpan.FromSeconds(4)) { Application.DoEvents(); Thread.Sleep(5); }
        Assert.IsTrue(done(), "Timed out waiting for the controlled input scenario.");
    }
    private sealed class DisconnectedHandler(Task? pending = null) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (pending is not null) await pending.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"result\":{\"connected\":false}}") };
        }
    }
    private sealed class Host : IHandySyncSessionHost, IHandyPlaybackHost
    {
        public AppSettings Settings { get; } = new() { ConnectionKey = "synthetic-saved-key", MpvIpcPipe = "synthetic-saved-pipe" };
        public bool IsClosing => false;
        public CancellationToken LifetimeCancellation => CancellationToken.None;
        public List<string> Messages { get; } = [];
        public void Post(Action callback) => throw new AssertFailedException("No form dispatch expected.");
        public void Log(string message) => Messages.Add(message);
        public bool IsPlaybackClosing => false;
        public void OnMpvDurationChanged(MpvSession session, double seconds) { }
        public void OnMpvDisconnected(MpvSession session) { }
        public Task StopPlaybackDeviceAsync(HandyApiClient client) => throw new AssertFailedException();
        public long DeviceTimeMs(double seconds) => 0;
        public long EstimatedServerTimeMs() => 0;
        public void SetPlaybackPosition(double seconds) { }
        public void SetPlaybackDuration(double seconds) { }
    }
}
