using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncConnectionWorkflowTests
{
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

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static HandyApiClient Client(string key, HttpMessageHandler transport) =>
        new(key, transport, new Uri("https://example.invalid/api/"), transport);
    private static HandySyncSessionController Create(Host host, Func<string, HandyApiClient> factory) =>
        new(host, new(), factory, disconnectDrainTimeout: TimeSpan.FromMilliseconds(20));
    private static void Select(HandySyncSessionController session)
    {
        var script = new Funscript();
        script.ReplaceActionsAtomically([new(0, 10), new(1000, 90)]);
        session.SelectScript(script, "selected");
    }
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
        public TaskCompletionSource Disposed { get; } = Signal();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Enqueue(path);
            if (before is not null) await before(path);
            if ((scenario == "info-failure" && path.EndsWith("/info"))
                || (scenario == "mode-failure" && path.EndsWith("/mode2"))
                || (scenario == "upload-failure" && path.EndsWith("/upload"))
                || (scenario == "setup-failure" && path.EndsWith("/setup")))
                throw new HttpRequestException("synthetic transport failure");
            var json = path switch
            {
                "/api/connected" => "{\"result\":{\"connected\":true}}",
                "/api/info" => JsonSerializer.Serialize(new { result = new { fw_status = scenario == "update-required" ? 2 : 0,
                    fw_version = scenario == "unsupported" ? "3.2.0" : "4.3.0" } }),
                "/api/servertime" => JsonSerializer.Serialize(new { server_time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }),
                "/api/capabilities" => "{\"result\":{\"slider\":0}}",
                "/api/hstp/offset" => "{\"result\":{\"offset\":0}}",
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
    private sealed class Host : IHandySyncSessionHost
    {
        public AppSettings Settings { get; } = new();
        public bool IsClosing => false;
        public CancellationToken LifetimeCancellation => CancellationToken.None;
        public ConcurrentQueue<string> Logs { get; } = new();
        public Action<string>? OnLog { get; set; }
        public void Post(Action callback) => throw new AssertFailedException("Connection must not call a form dispatcher.");
        public void Log(string message) { Logs.Enqueue(message); OnLog?.Invoke(message); }
    }
}
