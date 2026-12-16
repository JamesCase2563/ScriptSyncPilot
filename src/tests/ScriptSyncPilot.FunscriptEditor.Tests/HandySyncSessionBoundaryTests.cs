using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.HandySync;
using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncSessionBoundaryTests
{
    [DataTestMethod]
    [DataRow("upload")]
    [DataRow("setup")]
    [DataRow("stale-version")]
    [DataRow("wrong-client")]
    [DataRow("success")]
    public void DetachRestoresTheSelectedScriptAndOnlyThenEstablishesReadiness(string scenario) => Task.Run(async () =>
    {
        using var controller = CreateController();
        var failurePath = scenario switch
        {
            "upload" => "/api/hosting/v2/upload",
            "setup" => "/api/hssp/setup",
            _ => null
        };
        using var device = new PlaybackRecordingHandler(failurePath);
        using var hosting = new PlaybackRecordingHandler(failurePath);
        using var client = new HandyApiClient("synthetic-key", device, new Uri("https://example.invalid/api/"), hosting);
        using var otherClient = new HandyApiClient("synthetic-other-key");
        using var session = new MpvSession();
        var script = new Funscript();
        controller.ReplaceHandyClient(client);
        controller.Mpv = session;
        controller.SelectScript(script, "");
        controller.SelectScript(script, "");
        controller.InstalledScriptClient = scenario == "wrong-client" ? otherClient : client;
        controller.InstalledScriptVersion = scenario is "wrong-client" or "success" ? 2 : 1;
        var host = new TestPlaybackHost();

        await controller.DetachMpvAsync(host).WaitAsync(TimeSpan.FromSeconds(2));

        var shouldBeReady = failurePath is null;
        Assert.AreEqual(shouldBeReady, controller.PlaybackReady,
            "A current client alone is insufficient: its installed script version must match the selection.");
        Assert.AreEqual(shouldBeReady ? "Handy ready" : "Idle", controller.State.Current.Status);
        Assert.AreSame(client, controller.Handy);
        Assert.IsNull(controller.Mpv);
        Assert.AreEqual(1, controller.DeviceCommandGate.CurrentCount);
        Assert.AreEqual(1, controller.SessionTransitionGate.CurrentCount);
        if (failurePath is not null) StringAssert.Contains(host.LastLog, "Could not install the selected script after stopping");
        else
        {
            Assert.AreSame(client, controller.InstalledScriptClient);
            Assert.AreEqual(controller.ScriptVersion, controller.InstalledScriptVersion);
        }
        Assert.AreEqual(scenario == "success" ? 0 : 1, hosting.Paths.Count,
            "Restoration must repair a stale version or wrong-client installation without re-uploading an installed selection.");

        using var nextSession = new MpvSession();
        typeof(MpvSession).GetProperty(nameof(MpvSession.IsPaused))!.SetValue(nextSession, false);
        typeof(MpvSession).GetProperty(nameof(MpvSession.Speed))!.SetValue(nextSession, 1.0);
        controller.Mpv = nextSession;
        await controller.HandleMpvPauseChangedAsync(host, nextSession, false);
        Assert.AreEqual(shouldBeReady ? 1 : 0, device.Paths.Count(path => path == "/api/hssp/play"),
            "Subsequent playback must not start a stale or unconfigured script.");
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow("upload", false)]
    [DataRow("setup", false)]
    [DataRow("setup", true)]
    public void DelayedDetachRestorationCannotChangeTheNewerClientsInstallationOrReadiness(string stage, bool fail) => Task.Run(async () =>
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockedPath = stage == "upload" ? "/api/hosting/v2/upload" : "/api/hssp/setup";
        using var transport = new RestoreHandler(async request =>
        {
            if (request.RequestUri!.AbsolutePath == blockedPath)
            {
                started.TrySetResult();
                await release.Task; // Retained work may outlive the original client selection.
                if (fail) throw new HttpRequestException("synthetic stale restoration failure");
            }
            return new(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(request.RequestUri!.AbsolutePath == "/api/hosting/v2/upload"
                    ? "{\"url\":\"https://example.invalid/script.csv\"}" : "{}")
            };
        });
        using var client = new HandyApiClient("old", transport, new Uri("https://example.invalid/api/"), transport);
        using var newer = new HandyApiClient("newer");
        using var controller = CreateController();
        using var mpv = new MpvSession();
        controller.ReplaceHandyClient(client);
        controller.Mpv = mpv;
        controller.SelectScript(new Funscript(), "selected");
        controller.InstalledScriptClient = client;
        controller.InstalledScriptVersion = 0;
        var host = new TestPlaybackHost();
        var detach = controller.DetachMpvAsync(host);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        controller.ReplaceHandyClient(newer);
        controller.InstalledScriptClient = newer;
        controller.InstalledScriptVersion = controller.ScriptVersion;
        Assert.IsTrue(controller.CompleteDevicePreparation(newer));
        release.TrySetResult();
        await detach.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreSame(newer, controller.Handy);
        Assert.AreSame(newer, controller.InstalledScriptClient);
        Assert.AreEqual(controller.ScriptVersion, controller.InstalledScriptVersion);
        Assert.IsTrue(controller.PlaybackReady);
        Assert.AreEqual("Handy ready", controller.State.Current.Status);
        Assert.IsNull(host.LastLog, "A stale restoration failure must not report against a newer client.");
        Assert.AreEqual(1, controller.DeviceCommandGate.CurrentCount);
        Assert.AreEqual(1, controller.SessionTransitionGate.CurrentCount);
    }).GetAwaiter().GetResult();

    private sealed class RestoreHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request);
    }

    [DataTestMethod]
    [DataRow("seek", true, 1.0)]
    [DataRow("seek", false, 0.5)]
    [DataRow("seek", false, 2.0)]
    [DataRow("seek", false, null)]
    [DataRow("seek", false, 1.0)]
    [DataRow("sync", true, 1.0)]
    [DataRow("sync", false, 0.5)]
    [DataRow("sync", false, 2.0)]
    [DataRow("sync", false, null)]
    [DataRow("sync", false, 1.0)]
    public void QueuedControllerPlaybackRechecksPauseAndSpeedAfterAcquiringDeviceGate(string producer, bool paused, double? speed) => Task.Run(async () =>
    {
        using var controller = CreateController();
        using var handler = new PlaybackRecordingHandler();
        using var client = new HandyApiClient("synthetic-key", handler, new Uri("https://example.invalid/api/"));
        using var session = new MpvSession();
        var host = new TestPlaybackHost();
        typeof(MpvSession).GetProperty(nameof(MpvSession.IsPaused))!.SetValue(session, false);
        typeof(MpvSession).GetProperty(nameof(MpvSession.Speed))!.SetValue(session, 1.0);
        controller.ReplaceHandyClient(client);
        controller.Mpv = session;
        HandySyncTestSession.Ready(controller);

        await controller.DeviceCommandGate.WaitAsync();
        Task queued;
        try
        {
            queued = producer == "seek"
                ? controller.HandleMpvPositionChangedAsync(host, session, 10)
                : controller.SynchronizePlaybackAsync(host);
            Assert.IsFalse(queued.IsCompleted, "The playback update must be queued behind the device command.");
            typeof(MpvSession).GetProperty(nameof(MpvSession.IsPaused))!.SetValue(session, paused);
            typeof(MpvSession).GetProperty(nameof(MpvSession.Speed))!.SetValue(session, speed);
        }
        finally { controller.DeviceCommandGate.Release(); }
        await queued.WaitAsync(TimeSpan.FromSeconds(2));

        var shouldSend = !paused && speed == 1.0;
        Assert.AreEqual(shouldSend ? 1 : 0, handler.Paths.Count,
            "A queued playback update must only reach the device if mpv is still playing at confirmed 1x.");
        if (shouldSend)
        {
            Assert.AreEqual(producer == "seek" ? "/api/hssp/play" : "/api/hssp/synctime", handler.Paths[0]);
            if (producer == "seek") StringAssert.Contains(host.LastLog, "Seek detected, resynced");
        }
        else Assert.IsNull(host.LastLog, "A skipped update must not report a successful resync.");
        Assert.AreEqual(1, controller.DeviceCommandGate.CurrentCount);
    }).GetAwaiter().GetResult();

    private sealed class PlaybackRecordingHandler(string? failurePath = null) : System.Net.Http.HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(
                path == failurePath ? System.Net.HttpStatusCode.ServiceUnavailable : System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.StringContent(path == "/api/hosting/v2/upload"
                    ? "{\"url\":\"https://example.invalid/script.csv\"}" : "{\"result\":{}}")
            });
        }
    }

    [TestMethod]
    public void StatePublisherNotifiesAttachedViewAndDeduplicatesEqualState()
    {
        using var controller = CreateController();
        var view = new TestView();
        controller.AttachView(view);
        controller.State.Publish(new HandySyncSessionViewState(true, false, false, false, "Attached"));
        controller.State.Publish(new HandySyncSessionViewState(true, false, false, false, "Attached"));

        Assert.AreEqual(2, view.States.Count);
        Assert.IsTrue(view.States[1].IsAttached);
    }

    [TestMethod]
    public void DetachedViewReceivesNoLaterStateChanges()
    {
        using var controller = CreateController();
        var view = new TestView();
        controller.AttachView(view);
        controller.DetachView(view);
        controller.State.Publish(new HandySyncSessionViewState(false, true, true, false, "Playing"));

        Assert.AreEqual(1, view.States.Count);
    }

    [TestMethod]
    public void SessionProjectionRequiresTheInstalledSelectedScriptForReadiness()
    {
        using var controller = CreateController();
        using var client = new HandyApiClient("synthetic-key");
        controller.SelectScript(new Funscript(), "first.funscript");
        controller.ReplaceHandyClient(client);
        controller.SetPlaybackReady(true);
        Assert.IsFalse(controller.State.Current.IsReady);
        controller.InstalledScriptClient = client;
        controller.InstalledScriptVersion = controller.ScriptVersion;
        controller.CompleteDevicePreparation();
        var ready = controller.State.Current;
        Assert.IsTrue(ready.IsReady);
        Assert.IsTrue(ready.IsConnected);
        Assert.IsTrue(ready.CanDisconnect);
        Assert.IsFalse(ready.CanConnect);
        controller.InstalledScriptVersion--;
        Assert.IsFalse(controller.State.Current.IsReady);
        controller.InstalledScriptVersion = controller.ScriptVersion;
        Assert.IsTrue(controller.State.Current.IsReady);

        controller.SelectScript(new Funscript(), "second.funscript");
        Assert.IsFalse(controller.State.Current.IsReady);
        Assert.IsTrue(controller.State.Current.IsConnected, "Connection is independent of installed-script readiness.");
        Assert.AreEqual("second.funscript", controller.State.Current.ScriptPath);
        Assert.AreEqual(ready.ScriptVersion + 1, controller.State.Current.ScriptVersion);
        Assert.AreEqual("first.funscript", ready.ScriptPath, "An already delivered immutable snapshot must retain its facts.");
        Assert.IsTrue(ready.IsReady);
    }

    [TestMethod]
    public void SessionProjectionRemainsAuthoritativeWithoutAnyRegisteredView()
    {
        using var controller = CreateController();
        controller.SetStatus("Offline editing");
        controller.SetOffset(230);
        controller.SetStrokeRange(25, 75);
        var state = controller.State.Current;
        Assert.AreEqual("Offline editing", state.Status);
        Assert.AreEqual(230, state.OffsetMilliseconds);
        Assert.AreEqual(25, state.StrokeMinimumPercent);
        Assert.AreEqual(75, state.StrokeMaximumPercent);
        Assert.IsTrue(state.CanEditOffset);
        Assert.IsTrue(state.CanEditStroke);
        controller.HandyDisconnecting = true;
        Assert.AreEqual(HandySyncConnectionPhase.Disconnecting, controller.State.Current.ConnectionPhase);
        Assert.IsFalse(controller.State.Current.CanEditOffset);
        Assert.IsFalse(controller.State.Current.CanToggleConnection);
        controller.HandyDisconnecting = false;
        Assert.IsTrue(controller.State.Current.CanEditOffset);
        controller.IsClosing = true;
        state = controller.State.Current;
        Assert.IsFalse(state.CanConnect || state.CanDisconnect || state.CanAttach || state.CanDetach || state.CanPlay || state.CanPause);
        Assert.IsFalse(state.CanEditOffset || state.CanEditStroke);
        controller.SetOffset(999);
        controller.SetStrokeRange(0, 100);
        Assert.AreEqual(230, controller.State.Current.OffsetMilliseconds, "Closing rejects edits, independently of view availability.");
        Assert.AreEqual(25, controller.State.Current.StrokeMinimumPercent);
    }

    [TestMethod]
    public void ConnectionAdmissionAndPhaseAreSessionOwnedWhilePreparationIsPending() => Task.Run(async () =>
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        using var handler = new RestoreHandler(async _ =>
        {
            await pending.Task;
            return new(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"result\":{\"connected\":false}}") };
        });
        using var controller = new HandySyncSessionController(new TestHost(), new HandySyncSessionState(),
            key => { attempts++; return new HandyApiClient(key, handler); });
        controller.SelectScript(new Funscript(), "selected");
        var connect = controller.ConnectHandyAsync("synthetic-key");
        var state = controller.State.Current;
        Assert.AreEqual(HandySyncConnectionPhase.Connecting, state.ConnectionPhase);
        Assert.IsFalse(state.CanConnect || state.CanDisconnect);
        Assert.IsFalse(await controller.ConnectHandyAsync("synthetic-key"));
        Assert.AreEqual(1, attempts);
        pending.SetResult(false);
        Assert.IsFalse(await connect);
        Assert.AreEqual(HandySyncConnectionPhase.Disconnected, controller.State.Current.ConnectionPhase);
        Assert.IsTrue(controller.State.Current.CanConnect);
    }).GetAwaiter().GetResult();

    [STATestMethod]
    public void FormControlPropertiesCannotOverwriteSessionFacts()
    {
        using var form = new ScriptSyncPilot.HandySync.MainForm(new AppSettings { DeviceOffsetMs = 140 },
            _ => throw new AssertFailedException("No client expected."), _ => { });
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var type = typeof(ScriptSyncPilot.HandySync.MainForm);
        ((Button)type.GetField("_connectButton", flags)!.GetValue(form)!).Enabled = false;
        ((Button)type.GetField("_disconnectButton", flags)!.GetValue(form)!).Enabled = true;
        ((Label)type.GetField("_status", flags)!.GetValue(form)!).Text = "presentation only";
        ((DeviceSliderControl)type.GetField("_offsetSlider", flags)!.GetValue(form)!).SetValues(999, 0);
        form.SessionController.PublishViewState();
        var state = form.SessionController.State.Current;
        Assert.IsTrue(state.CanConnect);
        Assert.IsFalse(state.CanDisconnect || state.IsConnected);
        Assert.AreEqual("Idle", state.Status);
        Assert.AreEqual(140, state.OffsetMilliseconds);
    }

    [TestMethod]
    public void QueuedDetachPublishesUnavailableTransportBeforeTheTransitionGateOpens() => Task.Run(async () =>
    {
        using var controller = CreateController();
        controller.Mpv = new MpvSession();
        controller.SetAttachmentObserved(true);
        await controller.SessionTransitionGate.WaitAsync();
        Task detach;
        try
        {
            detach = controller.DetachMpvAsync(new TestPlaybackHost(), stopDevice: false);
            Assert.IsFalse(detach.IsCompleted);
            var state = controller.State.Current;
            Assert.IsFalse(state.CanAttach || state.CanDetach || state.CanPlay || state.CanPause);
        }
        finally { controller.SessionTransitionGate.Release(); }
        await detach;
        Assert.IsTrue(controller.State.Current.CanAttach);
        Assert.IsFalse(controller.State.Current.CanDetach);
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void ConnectionFailureStatusIsCommittedBeforeReportingToTheHostLog()
    {
        using var controller = CreateController();
        var host = new TestConnectionHost();
        var status = controller.ReportConnectionFailure(host, new IOException("Synthetic safe connection failure."));
        Assert.AreEqual("Handy error; see log", status);
        Assert.AreEqual(status, controller.State.Current.Status);
        StringAssert.Contains(host.LastLog, "Synthetic safe connection failure.");
    }

    [TestMethod]
    public void DisconnectStopsDeviceOnlyForTheClientWithInstalledScript()
    {
        var installed = new HandyApiClient("installed");
        var replacement = new HandyApiClient("replacement");

        Assert.IsTrue(HandySyncSessionController.ShouldStopDeviceOnDisconnect(installed, installed));
        Assert.IsFalse(HandySyncSessionController.ShouldStopDeviceOnDisconnect(installed, replacement));
        Assert.IsFalse(HandySyncSessionController.ShouldStopDeviceOnDisconnect(installed, null));

        installed.Dispose();
        replacement.Dispose();
    }

    [TestMethod]
    public void DisconnectPreparationIsNormalAndDetachesClient()
    {
        using var controller = CreateController();
        var client = new HandyApiClient("normal");
        controller.ReplaceHandyClient(client);

        var preparation = controller.BeginDisconnect();

        Assert.AreSame(client, preparation.Client);
        Assert.IsFalse(preparation.ShouldStopDevice);
        Assert.IsNull(controller.Handy);
    }

    [TestMethod]
    public void DisconnectDrainReportsTimeoutWhileGateIsHeld() => Task.Run(async () =>
    {
        using var controller = CreateController();
        await controller.DeviceCommandGate.WaitAsync();
        try
        {
            var result = await controller.DrainDisconnectAsync(TimeSpan.FromMilliseconds(10));
            Assert.IsTrue(result.TimedOut);
        }
        finally { controller.DeviceCommandGate.Release(); }
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void CanceledShutdownStillClearsCurrentClient()
    {
        using var controller = CreateController();
        controller.ReplaceHandyClient(new HandyApiClient("canceled"));
        controller.IsClosing = true;
        controller.LifetimeCts.Cancel();

        var preparation = controller.BeginDisconnect();

        Assert.IsNotNull(preparation.Client);
        Assert.IsNull(controller.Handy);
    }

    [TestMethod]
    public void RepeatedDisconnectPreparationIsIdempotent()
    {
        using var controller = CreateController();
        controller.ReplaceHandyClient(new HandyApiClient("repeated"));

        var first = controller.BeginDisconnect();
        var second = controller.BeginDisconnect();

        Assert.IsNotNull(first.Client);
        Assert.IsNull(second.Client);
        Assert.IsTrue(controller.HandyDisconnecting);
    }

    [TestMethod]
    public void StaleClientIsRejectedAfterReplacementOrDisconnectBegins()
    {
        using var controller = CreateController();
        var original = new HandyApiClient("original");
        var replacement = new HandyApiClient("replacement");
        controller.ReplaceHandyClient(original);

        Assert.IsTrue(controller.IsCurrentHandyClient(original));
        controller.ReplaceHandyClient(replacement);
        Assert.IsFalse(controller.IsCurrentHandyClient(original));
        Assert.IsTrue(controller.IsCurrentHandyClient(replacement));

        controller.BeginDisconnect();
        Assert.IsFalse(controller.IsCurrentHandyClient(replacement));
    }

    [TestMethod]
    public void ConnectionCreationIsRejectedDuringClosingOrCancellation()
    {
        using var controller = CreateController();
        var host = new TestConnectionHost();
        controller.SelectScript(new Funscript(), "");
        controller.IsClosing = true;
        Assert.IsFalse(controller.TryCreateHandyClient(host, "key", out _));

        controller.IsClosing = false;
        controller.LifetimeCts.Cancel();
        Assert.IsFalse(controller.TryCreateHandyClient(host, "key", out _));
    }

    [TestMethod]
    public void LateFirmwareReadCannotEnableControlsForReplacementClient() => Task.Run(async () =>
    {
        using var controller = CreateController();
        using var transport = new DelayedFirmwareHandler();
        using var original = new HandyApiClient("old", transport, new Uri("https://example.test/api/"));
        var host = new TestConnectionHost();
        controller.ReplaceHandyClient(original);

        var validation = controller.ValidateFirmwareAndGateAsync(host, original);
        await transport.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        controller.ReplaceHandyClient(new HandyApiClient("replacement"));
        transport.Complete.TrySetResult();

        Assert.IsFalse(await validation.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.IsFalse(controller.DeviceControlsSupported);
        Assert.IsNull(host.LastLog);
        Assert.AreEqual(1, controller.DeviceCommandGate.CurrentCount);
    }).GetAwaiter().GetResult();

    private sealed class DelayedFirmwareHandler : System.Net.Http.HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Complete.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new(System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.StringContent("""{"result":{"fw_version":"4.3.0","fw_status":0}}""")
            };
        }
    }

    [TestMethod]
    public void PlaybackContextRejectsStaleSessionAndClient()
    {
        using var controller = CreateController();
        var host = new TestPlaybackHost();
        using var currentSession = new MpvSession();
        using var staleSession = new MpvSession();
        using var currentClient = new HandyApiClient("current");
        using var staleClient = new HandyApiClient("stale");
        controller.Mpv = currentSession;
        controller.ReplaceHandyClient(currentClient);
        HandySyncTestSession.Ready(controller);

        Assert.IsTrue(controller.IsCurrentPlaybackContext(currentSession, currentClient, host));
        Assert.IsFalse(controller.IsCurrentPlaybackContext(staleSession, currentClient, host));
        Assert.IsFalse(controller.IsCurrentPlaybackContext(currentSession, staleClient, host));
        controller.BeginDisconnect();
        Assert.IsFalse(controller.IsCurrentPlaybackContext(currentSession, currentClient, host));
    }

    private static HandySyncSessionController CreateController() => new(
        new TestHost(), new HandySyncSessionState(),
        _ => throw new AssertFailedException("No Handy client expected."));

    private sealed class TestView : IHandySyncSessionView
    {
        public List<HandySyncSessionViewState> States { get; } = [];
        public void OnSessionStateChanged(HandySyncSessionViewState state) => States.Add(state);
        public void OnSessionLogMessage(string message) { }
    }

    private sealed class TestHost : IHandySyncSessionHost
    {
        public AppSettings Settings { get; } = new();
        public bool IsClosing => false;
        public CancellationToken LifetimeCancellation => CancellationToken.None;
        public void Post(Action callback) => callback();
        public void Log(string message) { }
    }

    private sealed class TestConnectionHost : IHandyConnectionHost
    {
        public AppSettings Settings { get; } = new();
        public bool IsClosing => false;
        public CancellationToken LifetimeCancellation => CancellationToken.None;
        public string? LastLog { get; private set; }
        public HandyApiClient CreateHandyClient(string connectionKey) => throw new NotSupportedException();
        public void Log(string message) => LastLog = message;
    }

    private sealed class TestPlaybackHost : IHandyPlaybackHost
    {
        public string? LastLog { get; private set; }
        public bool IsPlaybackClosing => false;
        public void OnMpvDurationChanged(MpvSession session, double seconds) { }
        public void OnMpvDisconnected(MpvSession session) { }
        public Task StopPlaybackDeviceAsync(HandyApiClient client) => Task.CompletedTask;
        public long DeviceTimeMs(double positionSeconds) => (long)(positionSeconds * 1000);
        public long EstimatedServerTimeMs() => 0;
        public void SetPlaybackPosition(double seconds) { }
        public void SetPlaybackDuration(double seconds) { }
        public void Log(string message) => LastLog = message;
    }
}
