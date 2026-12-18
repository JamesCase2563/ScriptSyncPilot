using System.Net;
using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncValueHealthTests
{
    [DataTestMethod]
    [DataRow("hstp/offset", false)]
    [DataRow("hstp/offset", true)]
    [DataRow("slider/stroke", false)]
    [DataRow("slider/stroke", true)]
    [DataRow("slider/state", false)]
    [DataRow("slider/state", true)]
    public void PollFailureAndRecoveryCommitWithoutPresentation(string endpoint, bool queuedView) => Task.Run(async () =>
    {
        var context = new QueuedContext();
        using var dispatcher = new HandySyncSessionDispatcher(context, deliveryThreadId: -1);
        var host = new Host();
        using var controller = new HandySyncSessionController(host, new(), _ => throw new AssertFailedException(), dispatcher);
        var view = new RecordingView();
        using var registration = queuedView ? controller.AttachView(view) : null;
        var fail = false;
        var writes = 0;
        using var handler = new Handler((request, _) =>
        {
            if (request.Method != HttpMethod.Get) writes++;
            return Task.FromResult(fail && request.RequestUri!.AbsolutePath == "/api/" + endpoint
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : DeviceResponse(request));
        });
        using var client = Client(handler);
        controller.ReplaceHandyClient(client);
        controller.DeviceControlsSupported = true;
        await controller.ReadAndAdoptDeviceControlsAsync(client);
        controller.DevicePollTimer.Stop();
        await controller.UpdateTemperatureAsync(client);
        var reports = 0;
        host.OnLog = message =>
        {
            if (!message.StartsWith("Device value polling failed:", StringComparison.Ordinal)) return;
            reports++;
            Assert.AreEqual(1, controller.PollFailureCounts[endpoint]);
            if (endpoint == "slider/state")
            {
                Assert.IsNull(controller.State.Current.MotorTemperature);
                Assert.IsTrue(controller.State.Current.IsTemperatureUnavailable);
                Assert.AreEqual(DeviceTemperatureBand.Normal, controller.State.Current.TemperatureBand);
            }
        };
        fail = true;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (endpoint == "slider/state") controller.DevicePollTick = 2;
            await controller.PollDeviceValuesAsync();
        }
        Assert.AreEqual(1, reports, "Only the first failure in a streak should be logged.");
        Assert.AreEqual(3, controller.PollFailureCounts[endpoint]);
        if (endpoint != "slider/state")
            Assert.AreEqual(HandySyncValueHealth.Unknown, endpoint == "hstp/offset"
                ? controller.State.Current.OffsetHealth : controller.State.Current.StrokeHealth);
        Assert.AreEqual(0, view.States.Count, "Application state must not wait for queued presentation.");
        fail = false;
        controller.DevicePollTick = 2;
        await controller.PollDeviceValuesAsync();
        Assert.IsFalse(controller.PollFailureCounts.ContainsKey(endpoint));
        Assert.AreEqual(250, host.Settings.DeviceOffsetMs);
        Assert.AreEqual(HandySyncValueHealth.Applied, controller.State.Current.OffsetHealth);
        Assert.AreEqual(HandySyncValueHealth.Applied, controller.State.Current.StrokeHealth);
        Assert.AreEqual(85d, controller.State.Current.MotorTemperature);
        Assert.IsFalse(controller.State.Current.IsTemperatureUnavailable);
        Assert.IsFalse(controller.DevicePollBusy);
        Assert.AreEqual(1, controller.DeviceCommandGate.CurrentCount);
        context.Drain();
        if (queuedView) Assert.AreEqual(controller.State.Current, view.States.Last());
        Assert.AreEqual(0, writes, "Adoption and delayed snapshot delivery must never issue device writes.");
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void StrokeWriteCommitsConfirmationAndPhysicalBoundsBeforeQueuedRendering(bool fail) => Task.Run(async () =>
    {
        var context = new QueuedContext();
        using var dispatcher = new HandySyncSessionDispatcher(context, deliveryThreadId: -1);
        var host = new Host();
        using var controller = new HandySyncSessionController(host, new(), _ => throw new AssertFailedException(), dispatcher);
        var view = new RecordingView();
        using var registration = controller.AttachView(view);
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        using var handler = new Handler((_, _) =>
        {
            Interlocked.Increment(ref writes);
            return Task.FromResult(fail ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : Json("{\"result\":{\"min\":0.25,\"max\":0.75,\"min_absolute\":27.5,\"max_absolute\":82.5}}"));
        });
        using var client = Client(handler);
        controller.ReplaceHandyClient(client);
        controller.DeviceControlsSupported = true;
        host.OnLog = message =>
        {
            if (!message.StartsWith("Device stroke", StringComparison.Ordinal)) return;
            var state = controller.State.Current;
            Assert.AreEqual(25, state.StrokeMinimumPercent);
            Assert.AreEqual(75, host.Settings.StrokeMaxPercent);
            Assert.AreEqual(fail ? HandySyncValueHealth.NotConfirmed : HandySyncValueHealth.Applied, state.StrokeHealth);
            Assert.AreEqual(fail ? null : (double?)27.5, state.StrokeMinimumMm);
            Assert.AreEqual(fail ? null : (double?)82.5, state.StrokeMaximumMm);
            Assert.AreEqual(0, view.States.Count);
            reported.TrySetResult();
        };
        controller.SetStrokeRange(25, 75);
        Assert.AreEqual(HandySyncValueHealth.Pending, controller.State.Current.StrokeHealth);
        await reported.Task.WaitAsync(TimeSpan.FromSeconds(3));
        context.Drain();
        Assert.AreEqual(controller.State.Current, view.States.Last());
        Assert.AreEqual(1, writes, "Rendering queued write confirmation must not enqueue another write.");
    }).GetAwaiter().GetResult();

    [STATestMethod]
    public void SessionPollTimerRunsWithoutAFormOrRegisteredView()
    {
        var host = new Host();
        using var controller = Create(host);
        var reads = 0;
        using var handler = new Handler((request, _) =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Interlocked.Increment(ref reads);
            return Task.FromResult(DeviceResponse(request));
        });
        using var client = Client(handler);
        controller.ReplaceHandyClient(client);
        controller.DeviceControlsSupported = true;
        controller.HasDeviceSlider = false;
        controller.DevicePollTimer.Interval = 10;
        controller.DevicePollTimer.Start();
        var timer = Stopwatch.StartNew();
        while ((controller.State.Current.OffsetMilliseconds != 250 || controller.DevicePollBusy) && timer.Elapsed < TimeSpan.FromSeconds(3)) { Application.DoEvents(); Thread.Sleep(5); }
        controller.DevicePollTimer.Stop();
        Assert.IsTrue(reads > 0);
        Assert.AreEqual(250, controller.State.Current.OffsetMilliseconds);
        Assert.AreEqual(250, host.Settings.DeviceOffsetMs);
        Assert.AreEqual(HandySyncValueHealth.Applied, controller.State.Current.OffsetHealth);
        Assert.IsFalse(controller.DevicePollBusy);
    }

    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _pending = new();
        public override void Post(SendOrPostCallback callback, object? state) => _pending.Enqueue((callback, state));
        public void Drain() { while (_pending.TryDequeue(out var item)) item.Callback(item.State); }
    }

    private sealed class RecordingView : IHandySyncSessionView
    {
        public List<HandySyncSessionViewState> States { get; } = [];
        public void OnSessionStateChanged(HandySyncSessionViewState state) => States.Add(state);
        public void OnSessionLogMessage(string message) { }
    }

    [TestMethod]
    public void OfflineAcceptedValuesAndPreferencesAreCommittedBeforeSnapshotObservers()
    {
        var host = new Host();
        using var controller = Create(host);
        var observed = 0;
        controller.State.Changed += state =>
        {
            observed++;
            Assert.AreEqual(state.OffsetMilliseconds, host.Settings.DeviceOffsetMs);
            Assert.AreEqual(state.StrokeMinimumPercent, host.Settings.StrokeMinPercent);
            Assert.AreEqual(state.StrokeMaximumPercent, host.Settings.StrokeMaxPercent);
            Assert.AreEqual(HandySyncValueHealth.Offline, state.OffsetHealth);
            Assert.AreEqual(HandySyncValueHealth.Offline, state.StrokeHealth);
        };
        controller.SetOffset(230);
        controller.SetStrokeRange(25, 75);
        Assert.AreEqual(2, observed);
        Assert.AreEqual(230, controller.State.Current.OffsetMilliseconds);
        Assert.IsNull(controller.OffsetWriteCts);
        Assert.IsNull(controller.StrokeWriteCts);
    }

    [TestMethod]
    public void InitialAdoptionCommitsValuesHealthMetadataAndPreferencesBeforeDiagnostics() => Task.Run(async () =>
    {
        var host = new Host();
        using var controller = Create(host);
        using var handler = new Handler((request, _) => Task.FromResult(DeviceResponse(request)));
        using var client = Client(handler);
        controller.ReplaceHandyClient(client);
        controller.DeviceControlsSupported = true;
        controller.AcceptOffset(-500);
        var offsetReported = false;
        var strokeReported = false;
        host.OnLog = message =>
        {
            var state = controller.State.Current;
            if (message.StartsWith("Device HSTP offset on connect:", StringComparison.Ordinal))
            {
                offsetReported = true;
                Assert.AreEqual(250, state.OffsetMilliseconds);
                Assert.AreEqual(250, host.Settings.DeviceOffsetMs);
                Assert.AreEqual(HandySyncValueHealth.Applied, state.OffsetHealth);
            }
            if (message.StartsWith("Device stroke on connect:", StringComparison.Ordinal))
            {
                strokeReported = true;
                Assert.AreEqual(20, state.StrokeMinimumPercent);
                Assert.AreEqual(80, host.Settings.StrokeMaxPercent);
                Assert.AreEqual(20d, state.StrokeMinimumMm);
                Assert.AreEqual(HandySyncValueHealth.Applied, state.StrokeHealth);
            }
        };
        await controller.ReadAndAdoptDeviceControlsAsync(client);
        controller.DevicePollTimer.Stop();
        Assert.IsTrue(offsetReported && strokeReported);
        Assert.AreEqual(110d, controller.State.Current.SliderSettings!.PhysicalMaximumMm);
        await controller.UpdateTemperatureAsync(client);
        Assert.AreEqual(85d, controller.State.Current.MotorTemperature);
        Assert.AreEqual(DeviceTemperatureBand.Hot, controller.State.Current.TemperatureBand);
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow("hstp/offset")]
    [DataRow("slider/stroke")]
    public void UnknownHealthSurvivesSuccessfulUnchangedReadsUntilAdjustmentEnds(string failingEndpoint) => Task.Run(async () =>
    {
        var host = new Host();
        using var controller = Create(host);
        var failing = false;
        using var handler = new Handler((request, _) => Task.FromResult(failing && request.RequestUri!.AbsolutePath == "/api/" + failingEndpoint
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : DeviceResponse(request)));
        using var client = Client(handler);
        controller.ReplaceHandyClient(client);
        controller.DeviceControlsSupported = true;
        await controller.ReadAndAdoptDeviceControlsAsync(client);
        controller.DevicePollTimer.Stop();
        failing = true;
        for (var attempt = 0; attempt < 3; attempt++) await controller.PollDeviceValuesAsync();
        HandySyncValueHealth Health() => failingEndpoint == "hstp/offset"
            ? controller.State.Current.OffsetHealth : controller.State.Current.StrokeHealth;
        Assert.AreEqual(HandySyncValueHealth.Unknown, Health());
        failing = false;
        using var adjustment = controller.AttachView(new View());
        adjustment.SetAdjusting(HandySyncSlider.Offset, true);
        adjustment.SetAdjusting(HandySyncSlider.Stroke, true);
        for (var attempt = 0; attempt < 2; attempt++) await controller.PollDeviceValuesAsync();
        Assert.AreEqual(HandySyncValueHealth.Unknown, Health());
        Assert.IsFalse(controller.PollFailureCounts.ContainsKey(failingEndpoint));
        adjustment.SetAdjusting(HandySyncSlider.Offset, false);
        adjustment.SetAdjusting(HandySyncSlider.Stroke, false);
        await controller.PollDeviceValuesAsync();
        Assert.AreEqual(HandySyncValueHealth.Applied, Health());
        Assert.AreEqual(250, controller.State.Current.OffsetMilliseconds);
        Assert.AreEqual(20, controller.State.Current.StrokeMinimumPercent);
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OffsetWriteCommitsAppliedOrNotConfirmedBeforeReporting(bool fail) => Task.Run(async () =>
    {
        var host = new Host();
        using var controller = Create(host);
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new Handler((_, _) => Task.FromResult(fail
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Json("{\"result\":{}}")));
        using var client = Client(handler);
        controller.ReplaceHandyClient(client);
        controller.DeviceControlsSupported = true;
        host.OnLog = message =>
        {
            if (!message.StartsWith("Device offset", StringComparison.Ordinal)) return;
            Assert.AreEqual(170, host.Settings.DeviceOffsetMs);
            Assert.AreEqual(170, controller.State.Current.OffsetMilliseconds);
            Assert.AreEqual(fail ? HandySyncValueHealth.NotConfirmed : HandySyncValueHealth.Applied,
                controller.State.Current.OffsetHealth);
            reported.SetResult();
        };
        controller.SetOffset(170);
        Assert.AreEqual(HandySyncValueHealth.Pending, controller.State.Current.OffsetHealth);
        await reported.Task.WaitAsync(TimeSpan.FromSeconds(3));
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void ClientReplacementAndDisconnectClearOldHealthAndPhysicalMetadataWithoutViews() => Task.Run(async () =>
    {
        var host = new Host();
        using var controller = Create(host);
        using var handler = new Handler((request, _) => Task.FromResult(DeviceResponse(request)));
        using var first = Client(handler);
        using var replacement = Client(new Handler((request, _) => Task.FromResult(DeviceResponse(request))));
        controller.ReplaceHandyClient(first);
        controller.DeviceControlsSupported = true;
        await controller.ReadAndAdoptDeviceControlsAsync(first);
        controller.DevicePollTimer.Stop();
        await controller.UpdateTemperatureAsync(first);
        controller.ReplaceHandyClient(replacement);
        var state = controller.State.Current;
        Assert.AreEqual(HandySyncValueHealth.Offline, state.OffsetHealth);
        Assert.IsNull(state.StrokeMinimumMm);
        Assert.IsNull(state.SliderSettings);
        Assert.IsNull(state.MotorTemperature);
        Assert.IsFalse(state.IsTemperatureUnavailable);
        await controller.DisconnectDeviceAsync(host, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        Assert.AreEqual(HandySyncConnectionPhase.Disconnected, controller.State.Current.ConnectionPhase);
        Assert.IsTrue(controller.State.Current.CanEditOffset);
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void ConnectionFailureStatusIsCommittedBeforeDiagnosticCallbackWithoutAView()
    {
        var host = new Host();
        using var controller = Create(host);
        var reported = false;
        host.OnLog = _ =>
        {
            reported = true;
            Assert.AreEqual("Handy error; see log", controller.State.Current.Status);
        };
        controller.ReportConnectionFailure(new IOException("Synthetic safe failure."));
        Assert.IsTrue(reported);
    }

    [TestMethod]
    public void PollRejectsReadFromAClientReplacedWhileTheRequestIsPending() => Task.Run(async () =>
    {
        var host = new Host();
        using var controller = Create(host);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new Handler(async (request, _) =>
        {
            started.TrySetResult();
            await release.Task;
            return DeviceResponse(request);
        });
        using var first = Client(handler);
        using var replacement = Client(new Handler((request, _) => Task.FromResult(DeviceResponse(request))));
        controller.ReplaceHandyClient(first);
        controller.DeviceControlsSupported = true;
        controller.AcceptOffset(125);
        var poll = controller.PollDeviceValuesAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        controller.ReplaceHandyClient(replacement);
        release.SetResult();
        await poll.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreSame(replacement, controller.Handy);
        Assert.AreEqual(125, controller.State.Current.OffsetMilliseconds);
        Assert.AreEqual(125, host.Settings.DeviceOffsetMs);
        Assert.AreEqual(HandySyncValueHealth.Offline, controller.State.Current.OffsetHealth);
        Assert.IsNull(controller.LastDeviceOffset);
    }).GetAwaiter().GetResult();

    private static HandySyncSessionController Create(Host host)
    {
        var controller = new HandySyncSessionController(host, new HandySyncSessionState(), _ => throw new AssertFailedException("No Handy client expected."));
        host.Controller = controller;
        return controller;
    }
    private static HandyApiClient Client(HttpMessageHandler handler) => new("synthetic-key", handler, new Uri("https://example.invalid/api/"));
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    private static HttpResponseMessage DeviceResponse(HttpRequestMessage request) => Json(request.RequestUri!.AbsolutePath switch
    {
        "/api/capabilities" => "{\"result\":{\"slider\":1}}",
        "/api/settings/slider" => "{\"result\":{\"x_limit_start\":0,\"x_limit_stop\":110,\"x_min_speed\":0,\"x_max_speed\":500,\"temp_high_trigger\":80,\"temp_hysteresis\":10}}",
        "/api/hstp/offset" => "{\"result\":{\"offset\":250}}",
        "/api/slider/stroke" => "{\"result\":{\"min\":0.2,\"max\":0.8,\"min_absolute\":20,\"max_absolute\":90}}",
        "/api/slider/state" => "{\"result\":{\"motor_temp\":85}}",
        _ => throw new AssertFailedException("Unexpected fake device request.")
    });
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request, cancellationToken);
    }
    private sealed class View : IHandySyncSessionView
    {
        public void OnSessionStateChanged(HandySyncSessionViewState state) { }
        public void OnSessionLogMessage(string message) { }
    }
    private sealed class Host : IHandySyncSessionHost, IHandyDisconnectHost
    {
        public HandySyncSessionController Controller { get; set; } = null!;
        public AppSettings Settings { get; } = new();
        public Action<string>? OnLog { get; set; }
        public void Log(string message) => OnLog?.Invoke(message);
        public void ReportDisconnectFailure(Exception error) => Assert.Fail(error.Message);
    }
}
