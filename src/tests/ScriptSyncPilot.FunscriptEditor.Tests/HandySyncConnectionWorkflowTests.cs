using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncConnectionWorkflowTests
{
    [STATestMethod]
    [DataRow("attach-first")]
    [DataRow("connect-first")]
    [DataRow("connecting")]
    public void AttachmentAndDeviceConnectionHaveIndependentLifetimes(string order)
    {
        var pipe = $"ssp-independent-{Guid.NewGuid():N}";
        using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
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
        var started = Signal();
        var release = Signal();
        using var transport = new Transport(before: async path =>
        {
            if (order != "connecting" || !path.EndsWith("/connected")) return;
            started.TrySetResult();
            await release.Task;
        });
        using var client = Client("key", transport);
        var host = new Host();
        var factoryCalls = 0;
        using var session = Create(host, _ => { factoryCalls++; return client; });
        Select(session);
        try
        {
            MpvSession? attached = null;
            if (order == "attach-first")
            {
                Complete(session.AttachMpvAsync(host, pipe));
                attached = session.Mpv;
                Assert.IsNotNull(attached);
                Assert.IsNull(session.Handy);
                Assert.IsTrue(session.State.Current.IsAttached);
                Assert.IsTrue(session.State.Current.CanConnect);
                Assert.AreEqual(0, factoryCalls);
            }

            var connect = session.ConnectHandyAsync("key");
            if (order == "connecting")
            {
                Complete(started.Task);
                Assert.AreEqual(HandySyncConnectionPhase.Connecting, session.State.Current.ConnectionPhase);
                Assert.AreEqual(0, session.DeviceCommandGate.CurrentCount);
                Assert.IsTrue(session.State.Current.CanAttach);
            }
            else Complete(connect);

            if (order != "attach-first")
            {
                if (order == "connect-first")
                {
                    Assert.IsTrue(connect.Result);
                    Assert.IsNull(session.Mpv);
                    Assert.IsTrue(session.PlaybackReady);
                    Assert.IsTrue(session.State.Current.CanAttach);
                }
                Complete(session.AttachMpvAsync(host, pipe));
                attached = session.Mpv;
            }
            release.TrySetResult();
            Complete(connect);
            Assert.IsTrue(connect.Result);
            Assert.IsNotNull(attached);
            Assert.AreSame(attached, session.Mpv);
            Assert.AreSame(client, session.Handy);
            Assert.IsTrue(session.State.Current.IsAttached);
            Assert.IsTrue(session.PlaybackReady);
            Assert.AreEqual(1, factoryCalls);
            Assert.AreEqual(1, transport.Paths.Count(path => path.EndsWith("/upload")));
            Assert.AreEqual(1, transport.Paths.Count(path => path.EndsWith("/setup")));
            Assert.AreEqual(15, transport.Paths.Count(path => path.EndsWith("/servertime")));

            Complete(session.DisconnectHandyAsync());
            Assert.IsTrue(transport.Disposed.Task.IsCompleted);
            Assert.IsNull(session.Handy);
            Assert.IsFalse(session.PlaybackReady);
            Assert.AreSame(attached, session.Mpv);
            Assert.IsTrue(session.State.Current.IsAttached);
            Assert.IsTrue(session.State.Current.CanTogglePlayback);
            Assert.IsTrue(session.State.Current.CanConnect);
            Assert.IsTrue(server.IsConnected);
            Complete(session.DetachMpvAsync(host));
            Assert.IsFalse(session.State.Current.IsAttached);
            Assert.IsNull(session.Mpv);
        }
        finally
        {
            release.TrySetResult();
            session.Dispose();
            stop.Cancel();
            server.Dispose();
            Complete(player);
        }
    }

    private static void Complete(Task task)
    {
        var timer = Stopwatch.StartNew();
        while (!task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(5))
        { Application.DoEvents(); Thread.Sleep(5); }
        Assert.IsTrue(task.IsCompleted, "Timed out waiting for the independent connection/attachment scenario.");
        task.GetAwaiter().GetResult();
    }

    [DataTestMethod]
    [DataRow("success")]
    [DataRow("unsupported")]
    [DataRow("update-required")]
    [DataRow("info-failure")]
    [DataRow("mode-failure")]
    [DataRow("upload-failure")]
    [DataRow("setup-failure")]
    public void CompleteConnectionAndFailureCleanupRunWithoutAForm(string scenario) => Task.Run(async () =>
    {
        using var handler = new Transport(scenario);
        using var client = Client("synthetic-private-key", handler);
        var host = new Host();
        var factoryCalls = 0;
        using var session = Create(host, key =>
        {
            Assert.AreEqual("synthetic-private-key", key);
            factoryCalls++;
            return client;
        });
        Select(session);
        Assert.AreEqual(scenario == "success", await session.ConnectHandyAsync("  synthetic-private-key  ").WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.AreEqual(1, factoryCalls);
        Assert.AreEqual(1, session.DeviceCommandGate.CurrentCount);
        Assert.AreEqual(1, session.SessionTransitionGate.CurrentCount);
        Assert.AreEqual("selected", session.SelectedScriptPath);
        if (scenario == "success")
        {
            Assert.AreSame(client, session.Handy);
            Assert.AreSame(client, session.InstalledScriptClient);
            Assert.AreEqual(session.ScriptVersion, session.InstalledScriptVersion);
            Assert.IsTrue(session.PlaybackReady);
            Assert.AreEqual(HandySyncConnectionPhase.Connected, session.State.Current.ConnectionPhase);
            Assert.IsTrue(session.State.Current.CanDisconnect);
            Assert.AreEqual(15, handler.Paths.Count(path => path.EndsWith("/servertime")));
            Assert.IsTrue(handler.Paths.Any(path => path.EndsWith("/capabilities")));
            Assert.IsTrue(handler.Paths.Any(path => path.EndsWith("/hstp/offset")));
            Assert.AreEqual(1, handler.Paths.Count(path => path.EndsWith("/upload")));
            Assert.AreEqual(1, handler.Paths.Count(path => path.EndsWith("/setup")));
        }
        else
        {
            Assert.IsNull(session.Handy);
            Assert.IsFalse(session.PlaybackReady);
            Assert.IsFalse(session.HandyDisconnecting);
            Assert.IsTrue(session.State.Current.CanConnect);
            Assert.IsTrue(handler.Disposed.Task.IsCompleted, "Failure cleanup must dispose the original client.");
            Assert.IsNull(session.DisconnectCompletionStatus);
            var expected = scenario switch
            {
                "unsupported" => "Firmware v4+ required",
                "update-required" => "Firmware update required",
                "info-failure" => "Firmware unverified; connection stopped",
                _ => "Handy error; see log"
            };
            Assert.AreEqual(expected, session.State.Current.Status);
            if (scenario is "unsupported" or "update-required" or "info-failure")
                Assert.IsFalse(handler.Paths.Any(path => path.EndsWith("/mode2") || path.EndsWith("/upload")));
        }
        Assert.IsTrue(host.Logs.All(message => !message.Contains("synthetic-private-key", StringComparison.Ordinal)
            && !message.Contains("https://example.invalid/private-script.csv", StringComparison.Ordinal)));
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void StaleConnectionSuccessOrFailureCannotChangeANewerReadyClient(bool failLate) => Task.Run(async () =>
    {
        var started = Signal();
        var release = Signal();
        using var oldTransport = new Transport(before: async path =>
        {
            if (!path.EndsWith("/connected")) return;
            started.TrySetResult();
            await release.Task;
            if (failLate) throw new HttpRequestException("synthetic stale connection failure");
        });
        using var newerTransport = new Transport();
        using var old = Client("old", oldTransport);
        using var newer = Client("newer", newerTransport);
        var host = new Host();
        using var session = Create(host, _ => old);
        Select(session);
        var connect = session.ConnectHandyAsync("old");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        MakeReady(session, newer);
        release.TrySetResult();
        Assert.IsFalse(await connect.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.AreSame(newer, session.Handy);
        Assert.IsTrue(session.PlaybackReady);
        Assert.AreEqual("Handy ready", session.State.Current.Status);
        Assert.AreEqual(0, newerTransport.Paths.Count);
        Assert.IsFalse(host.Logs.Any(message => message.StartsWith("Handy error:", StringComparison.Ordinal)));
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow("connected")]
    [DataRow("setup")]
    public void DisconnectDuringConnectionRetainsTransportAndBlocksReconnectUntilCleanup(string stage) => Task.Run(async () =>
    {
        var started = Signal();
        var release = Signal();
        var finished = Signal();
        using var transport = new Transport(before: async path =>
        {
            if (!path.EndsWith('/' + stage)) return;
            started.TrySetResult();
            await release.Task; // The HTTP operation deliberately outlives cancellation.
        });
        using var client = Client("old", transport);
        var host = new Host();
        var factoryCalls = 0;
        using var session = Create(host, _ => { factoryCalls++; return client; });
        Select(session);
        var connect = session.ConnectHandyAsync("old");
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            session.State.Changed += _ =>
            {
                if (!session.HandyDisconnecting && session.Handy is null) finished.TrySetResult();
            };
            await session.DisconnectHandyAsync().WaitAsync(TimeSpan.FromSeconds(3));
            Assert.IsFalse(await connect.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.IsTrue(session.HandyDisconnecting);
            Assert.IsFalse(transport.Disposed.Task.IsCompleted);
            Assert.AreEqual(0, session.DeviceCommandGate.CurrentCount);
            Assert.IsFalse(await session.ConnectHandyAsync("another-key"));
            Assert.AreEqual(1, factoryCalls);
            release.TrySetResult();
            await Task.WhenAll(transport.Disposed.Task, finished.Task).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.IsFalse(session.HandyDisconnecting);
            Assert.IsNull(session.Handy);
            Assert.IsFalse(session.PlaybackReady);
            Assert.IsTrue(session.State.Current.CanConnect);
            Assert.AreEqual(1, session.DeviceCommandGate.CurrentCount);
            Assert.IsFalse(host.Logs.Any(message => message.StartsWith("Handy error:", StringComparison.Ordinal)));
        }
        finally { release.TrySetResult(); }
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void FailureLogObserverCannotCauseCleanupOfAReplacementConnection() => Task.Run(async () =>
    {
        using var transport = new Transport("setup-failure");
        using var newerTransport = new Transport();
        using var old = Client("old", transport);
        using var newer = Client("newer", newerTransport);
        var host = new Host();
        using var session = Create(host, _ => old);
        Select(session);
        var replaced = false;
        host.OnLog = message =>
        {
            if (replaced || !message.StartsWith("Handy error:", StringComparison.Ordinal)) return;
            replaced = true;
            MakeReady(session, newer);
        };
        Assert.IsFalse(await session.ConnectHandyAsync("old").WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.IsTrue(replaced);
        Assert.AreSame(newer, session.Handy);
        Assert.IsTrue(session.PlaybackReady);
        Assert.AreEqual("Handy ready", session.State.Current.Status);
        Assert.AreEqual(0, newerTransport.Paths.Count);
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow("adopt-slider")]
    [DataRow("adopt-no-slider")]
    [DataRow("adopt-capability-failure")]
    public void PreparationReusesClockCapabilityAdoptionAndCachedInstallationWithoutWrites(string scenario) => Task.Run(async () =>
    {
        using var transport = new Transport(scenario);
        using var client = Client("key", transport);
        var host = new Host();
        var factoryCalls = 0;
        using var session = Create(host, _ => { factoryCalls++; return client; });
        Select(session);
        session.AcceptOffset(-70);
        session.AcceptStroke(25, 75);
        Assert.IsTrue(await session.ConnectHandyAsync("key").WaitAsync(TimeSpan.FromSeconds(3)));
        var hasSlider = scenario == "adopt-slider";
        var expected = new List<string> { "/api/connected", "/api/info", "/api/mode2" };
        expected.AddRange(Enumerable.Repeat("/api/servertime", 15));
        expected.AddRange(["/api/capabilities", "/api/settings/slider", "/api/hstp/offset"]);
        if (hasSlider) expected.Add("/api/slider/stroke");
        expected.AddRange(["/api/hosting/v2/upload", "/api/hssp/setup"]);
        CollectionAssert.AreEqual(expected, transport.Paths.ToArray());
        var state = session.State.Current;
        Assert.IsTrue(state.IsReady);
        Assert.AreEqual(175, state.OffsetMilliseconds);
        Assert.AreEqual(175, host.Settings.DeviceOffsetMs);
        Assert.AreEqual(HandySyncValueHealth.Applied, state.OffsetHealth);
        Assert.AreEqual(hasSlider ? 20 : 25, state.StrokeMinimumPercent);
        Assert.AreEqual(hasSlider ? 80 : 75, state.StrokeMaximumPercent);
        Assert.AreEqual(state.StrokeMinimumPercent, host.Settings.StrokeMinPercent);
        Assert.AreEqual(state.StrokeMaximumPercent, host.Settings.StrokeMaxPercent);
        Assert.AreEqual(hasSlider, state.CanEditStroke);
        Assert.AreEqual(hasSlider ? HandySyncValueHealth.Applied
            : scenario == "adopt-no-slider" ? HandySyncValueHealth.NoSlider : HandySyncValueHealth.CapabilitiesUnavailable, state.StrokeHealth);
        Assert.AreEqual(new HandySyncSliderSettings(5, 95, 20, 400), state.SliderSettings);
        if (hasSlider)
        {
            Assert.AreEqual(10d, state.StrokeMinimumMm);
            Assert.AreEqual(90d, state.StrokeMaximumMm);
        }
        Assert.IsTrue(transport.Requests.Where(request => request.Path.EndsWith("/hstp/offset")
            || request.Path.EndsWith("/slider/stroke")).All(request => request.Method == "GET"), "Connection adopts device values without sending slider writes.");
        Assert.IsTrue(Math.Abs(session.ClockOffsetMs - 10000) < 1000, "The clock operation must adopt the fake server's ten-second offset.");
        var requestCount = transport.Paths.Count;
        await session.EnsureCurrentScriptInstalledAsync(client);
        Assert.AreEqual(session.ScriptVersion, await session.CompleteDevicePreparationAsync(client));
        Assert.AreEqual(requestCount, transport.Paths.Count, "Repeated completion must reuse the installed version without another upload/setup.");
        Assert.AreEqual(1, factoryCalls);
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void PreparationUsesTheSessionDeviceGateForEveryDeviceAndHostingRequest() => Task.Run(async () =>
    {
        HandySyncSessionController? owner = null;
        using var transport = new Transport("adopt-slider", before: _ =>
        {
            Assert.IsNotNull(owner);
            Assert.AreEqual(0, owner.DeviceCommandGate.CurrentCount, "Every preparation/clock/adoption/upload/setup request must hold the session's device gate.");
            return Task.CompletedTask;
        });
        using var client = Client("key", transport);
        var factoryCalls = 0;
        using var session = Create(new Host(), _ => { factoryCalls++; return client; });
        owner = session;
        Select(session);
        var gate = session.DeviceCommandGate;
        await gate.WaitAsync();
        Task<bool> connect;
        try
        {
            connect = session.ConnectHandyAsync("key");
            Assert.IsFalse(connect.IsCompleted);
            Assert.AreEqual(1, factoryCalls);
            Assert.AreEqual(0, transport.Paths.Count, "A held session gate must block the first request, not just script installation.");
            Assert.IsFalse(await session.ConnectHandyAsync("duplicate"));
        }
        finally { gate.Release(); }
        Assert.IsTrue(await connect.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.AreSame(gate, session.DeviceCommandGate);
        Assert.AreEqual(1, gate.CurrentCount);
        Assert.AreEqual(1, factoryCalls);
        Assert.AreEqual(1, transport.Paths.Count(path => path.EndsWith("/upload")));
        await session.DisconnectHandyAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(1, gate.CurrentCount);
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void ReplacementAndReconnectReuseOneFactoryGateAndTimerOwner() => Task.Run(async () =>
    {
        using var firstTransport = new Transport("adopt-slider");
        using var secondTransport = new Transport("adopt-no-slider");
        using var first = Client("first", firstTransport);
        using var second = Client("second", secondTransport);
        var factoryKeys = new List<string>();
        using var session = new HandySyncSessionController(new Host(), new(), key =>
        {
            factoryKeys.Add(key);
            return factoryKeys.Count == 1 ? first : second;
        }, loadScript: _ => Script());
        Select(session);
        var deviceGate = session.DeviceCommandGate;
        var transitionGate = session.SessionTransitionGate;
        var pollTimer = session.DevicePollTimer;
        var syncTimer = session.SyncTimer;
        Assert.IsTrue(await session.ConnectHandyAsync("first").WaitAsync(TimeSpan.FromSeconds(3)));
        var replacement = session.LoadScript("replacement")!;
        await replacement.SetupCompletion.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreSame(first, session.Handy);
        Assert.AreSame(first, session.InstalledScriptClient);
        Assert.AreEqual(replacement.Version, session.InstalledScriptVersion);
        Assert.AreEqual(1, factoryKeys.Count, "Script replacement must use the connected client, not invoke a factory.");
        Assert.AreEqual(2, firstTransport.Paths.Count(path => path.EndsWith("/upload")));
        Assert.AreEqual(15, firstTransport.Paths.Count(path => path.EndsWith("/servertime")), "Replacement must not repeat connection preparation.");
        await session.DisconnectHandyAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.IsTrue(firstTransport.Disposed.Task.IsCompleted);
        Assert.IsTrue(await session.ConnectHandyAsync("second").WaitAsync(TimeSpan.FromSeconds(3)));
        CollectionAssert.AreEqual(new[] { "first", "second" }, factoryKeys);
        Assert.AreSame(second, session.Handy);
        Assert.AreSame(second, session.InstalledScriptClient);
        Assert.AreEqual(replacement.Version, session.InstalledScriptVersion);
        Assert.AreEqual(15, secondTransport.Paths.Count(path => path.EndsWith("/servertime")));
        Assert.AreEqual(1, secondTransport.Paths.Count(path => path.EndsWith("/upload")));
        Assert.AreSame(deviceGate, session.DeviceCommandGate);
        Assert.AreSame(transitionGate, session.SessionTransitionGate);
        Assert.AreSame(pollTimer, session.DevicePollTimer);
        Assert.AreSame(syncTimer, session.SyncTimer);
        Assert.AreEqual(1, deviceGate.CurrentCount);
        Assert.AreEqual(1, transitionGate.CurrentCount);
        await session.DisconnectHandyAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.IsTrue(secondTransport.Disposed.Task.IsCompleted);
    }).GetAwaiter().GetResult();

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static HandyApiClient Client(string key, HttpMessageHandler transport) =>
        new(key, transport, new Uri("https://example.invalid/api/"), transport);
    private static HandySyncSessionController Create(Host host, Func<string, HandyApiClient> factory) =>
        new(host, new(), factory, disconnectDrainTimeout: TimeSpan.FromMilliseconds(20));
    private static void Select(HandySyncSessionController session)
    {
        session.SelectScript(Script(), "selected");
    }
    private static Funscript Script() { var script = new Funscript(); script.ReplaceActionsAtomically([new(0, 10), new(1000, 90)]); return script; }
    private static void MakeReady(HandySyncSessionController session, HandyApiClient client)
    {
        session.ReplaceHandyClient(client);
        session.InstalledScriptClient = client;
        session.InstalledScriptVersion = session.ScriptVersion;
        Assert.IsTrue(session.CompleteDevicePreparation(client));
    }
    private sealed class Transport(string scenario = "success", Func<string, Task>? before = null) : HttpMessageHandler
    {
        public ConcurrentQueue<string> Paths { get; } = new();
        public ConcurrentQueue<(string Method, string Path)> Requests { get; } = new();
        public TaskCompletionSource Disposed { get; } = Signal();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Enqueue(path);
            Requests.Enqueue((request.Method.Method, path));
            if (before is not null) await before(path);
            if ((scenario == "info-failure" && path.EndsWith("/info"))
                || (scenario == "mode-failure" && path.EndsWith("/mode2"))
                || (scenario == "upload-failure" && path.EndsWith("/upload"))
                || (scenario == "setup-failure" && path.EndsWith("/setup"))
                || (scenario == "adopt-capability-failure" && path.EndsWith("/capabilities")))
                throw new HttpRequestException("synthetic transport failure");
            var json = path switch
            {
                "/api/connected" => "{\"result\":{\"connected\":true}}",
                "/api/info" => JsonSerializer.Serialize(new { result = new { fw_status = scenario == "update-required" ? 2 : 0,
                    fw_version = scenario == "unsupported" ? "3.2.0" : "4.3.0" } }),
                "/api/servertime" => JsonSerializer.Serialize(new { server_time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + (scenario.StartsWith("adopt-", StringComparison.Ordinal) ? 10000 : 0) }),
                "/api/capabilities" => scenario == "adopt-slider" ? "{\"result\":{\"slider\":1}}" : "{\"result\":{\"slider\":0}}",
                "/api/hstp/offset" => scenario.StartsWith("adopt-", StringComparison.Ordinal) ? "{\"result\":{\"offset\":175}}" : "{\"result\":{\"offset\":0}}",
                "/api/slider/stroke" => "{\"result\":{\"min\":0.2,\"max\":0.8,\"min_absolute\":10,\"max_absolute\":90}}",
                "/api/settings/slider" => scenario.StartsWith("adopt-", StringComparison.Ordinal)
                    ? "{\"result\":{\"x_limit_start\":5,\"x_limit_stop\":95,\"x_min_speed\":20,\"x_max_speed\":400}}" : "{\"result\":{}}",
                "/api/hosting/v2/upload" => "{\"url\":\"https://example.invalid/private-script.csv\"}",
                _ => "{\"result\":{}}"
            };
            return new(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) Disposed.TrySetResult();
            base.Dispose(disposing);
        }
    }
    private sealed class Host : IHandySyncSessionHost, IHandyPlaybackHost
    {
        public bool IsPlaybackClosing => false;
        public void OnMpvDurationChanged(MpvSession session, double seconds) { }
        public void OnMpvDisconnected(MpvSession session) { }
        public Task StopPlaybackDeviceAsync(HandyApiClient client) => throw new AssertFailedException("No device stop callback expected for a detached Handy.");
        public long DeviceTimeMs(double seconds) => 0;
        public long EstimatedServerTimeMs() => 0;
        public void SetPlaybackPosition(double seconds) { }
        public void SetPlaybackDuration(double seconds) { }
        public AppSettings Settings { get; } = new();
        public ConcurrentQueue<string> Logs { get; } = new();
        public Action<string>? OnLog { get; set; }
        public void Log(string message) { Logs.Enqueue(message); OnLog?.Invoke(message); }
    }
}
