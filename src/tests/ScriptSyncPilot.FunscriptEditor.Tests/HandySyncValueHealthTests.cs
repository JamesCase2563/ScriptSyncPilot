using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncValueHealthTests
{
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
    public async Task InitialAdoptionCommitsValuesHealthMetadataAndPreferencesBeforeDiagnostics()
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
        await controller.ReadAndAdoptDeviceControlsAsync(host, client);
        controller.DevicePollTimer.Stop();
        Assert.IsTrue(offsetReported && strokeReported);
        Assert.AreEqual(110d, controller.State.Current.SliderSettings!.PhysicalMaximumMm);
        await controller.UpdateTemperatureAsync(host, client);
        Assert.AreEqual(85d, controller.State.Current.MotorTemperature);
        Assert.AreEqual(DeviceTemperatureBand.Hot, controller.State.Current.TemperatureBand);
    }

    [DataTestMethod]
    [DataRow("hstp/offset")]
    [DataRow("slider/stroke")]
    public async Task UnknownHealthSurvivesSuccessfulUnchangedReadsUntilAdjustmentEnds(string failingEndpoint)
    {
        var host = new Host();
        using var controller = Create(host);
        var failing = false;
        using var handler = new Handler((request, _) => Task.FromResult(failing && request.RequestUri!.AbsolutePath == "/api/" + failingEndpoint
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : DeviceResponse(request)));
        using var client = Client(handler);
        controller.ReplaceHandyClient(client);
        controller.DeviceControlsSupported = true;
        await controller.ReadAndAdoptDeviceControlsAsync(host, client);
        controller.DevicePollTimer.Stop();
        failing = true;
        for (var attempt = 0; attempt < 3; attempt++) await controller.PollDeviceValuesAsync(host);
        HandySyncValueHealth Health() => failingEndpoint == "hstp/offset"
            ? controller.State.Current.OffsetHealth : controller.State.Current.StrokeHealth;
        Assert.AreEqual(HandySyncValueHealth.Unknown, Health());
        failing = false;
        using var adjustment = controller.AttachView(new View());
        adjustment.SetAdjusting(HandySyncSlider.Offset, true);
        adjustment.SetAdjusting(HandySyncSlider.Stroke, true);
        for (var attempt = 0; attempt < 2; attempt++) await controller.PollDeviceValuesAsync(host);
        Assert.AreEqual(HandySyncValueHealth.Unknown, Health());
        Assert.IsFalse(controller.PollFailureCounts.ContainsKey(failingEndpoint));
        adjustment.SetAdjusting(HandySyncSlider.Offset, false);
        adjustment.SetAdjusting(HandySyncSlider.Stroke, false);
        await controller.PollDeviceValuesAsync(host);
        Assert.AreEqual(HandySyncValueHealth.Applied, Health());
        Assert.AreEqual(250, controller.State.Current.OffsetMilliseconds);
        Assert.AreEqual(20, controller.State.Current.StrokeMinimumPercent);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OffsetWriteCommitsAppliedOrNotConfirmedBeforeReporting(bool fail)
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
    }

    [TestMethod]
    public async Task ClientReplacementAndDisconnectClearOldHealthAndPhysicalMetadataWithoutViews()
    {
        var host = new Host();
        using var controller = Create(host);
        using var handler = new Handler((request, _) => Task.FromResult(DeviceResponse(request)));
        using var first = Client(handler);
        using var replacement = Client(new Handler((request, _) => Task.FromResult(DeviceResponse(request))));
        controller.ReplaceHandyClient(first);
        controller.DeviceControlsSupported = true;
        await controller.ReadAndAdoptDeviceControlsAsync(host, first);
        controller.DevicePollTimer.Stop();
        await controller.UpdateTemperatureAsync(host, first);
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
    }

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
        controller.ReportConnectionFailure(host, new IOException("Synthetic safe failure."));
        Assert.IsTrue(reported);
    }

    [TestMethod]
    public async Task PollRejectsReadFromAClientReplacedWhileTheRequestIsPending()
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
        var poll = controller.PollDeviceValuesAsync(host);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        controller.ReplaceHandyClient(replacement);
        release.SetResult();
        await poll.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreSame(replacement, controller.Handy);
        Assert.AreEqual(125, controller.State.Current.OffsetMilliseconds);
        Assert.AreEqual(125, host.Settings.DeviceOffsetMs);
        Assert.AreEqual(HandySyncValueHealth.Offline, controller.State.Current.OffsetHealth);
        Assert.IsNull(controller.LastDeviceOffset);
    }

    private static HandySyncSessionController Create(Host host)
    {
        var controller = new HandySyncSessionController(host, new HandySyncSessionState(), () => Task.FromResult(false), () => Task.CompletedTask);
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
    private sealed class Host : IHandySyncSessionHost, IHandyDevicePollHost, IHandyConnectionHost, IHandyDisconnectHost
    {
        public HandySyncSessionController Controller { get; set; } = null!;
        public AppSettings Settings { get; } = new();
        public Funscript? Script => Controller.SelectedScript;
        public long ScriptVersion => Controller.ScriptVersion;
        public string ConnectionKey => "synthetic-key";
        public bool IsClosing => Controller.IsClosing;
        public CancellationToken LifetimeCancellation => Controller.LifetimeCts.Token;
        public Action<string>? OnLog { get; set; }
        public void Post(Action callback) => throw new AssertFailedException("No form dispatch expected.");
        public void Log(string message) => OnLog?.Invoke(message);
        public void ReportPollFailure(string endpoint, Exception error, int failureCount) { }
        public void ReportDisconnectFailure(Exception error) => Assert.Fail(error.Message);
        public HandyApiClient CreateHandyClient(string connectionKey) => throw new AssertFailedException("No connection workflow expected.");
    }
}
