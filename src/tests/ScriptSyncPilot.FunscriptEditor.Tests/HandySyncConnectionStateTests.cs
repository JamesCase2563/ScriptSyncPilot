using System.Collections.Concurrent;
using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncConnectionStateTests
{
    [DataTestMethod]
    [DataRow("absent", false)]
    [DataRow("hidden", false)]
    [DataRow("queued", false)]
    [DataRow("ended", false)]
    [DataRow("absent", true)]
    [DataRow("hidden", true)]
    [DataRow("queued", true)]
    [DataRow("ended", true)]
    public void SessionPublishesReadyPendingAndCompletedFactsWithoutViewDelivery(string mode, bool failureStatus) => Task.Run(async () =>
    {
        var stopStarted = Signal();
        var release = Signal();
        var completed = Signal();
        using var transport = new StopTransport(async () =>
        {
            stopStarted.TrySetResult();
            await release.Task;
            return Json();
        });
        using var client = new HandyApiClient("synthetic-key", transport);
        var context = new QueuedContext(mode == "ended");
        using var dispatcher = new HandySyncSessionDispatcher(context, deliveryThreadId: 0);
        using var session = Create(new Host(), dispatcher);
        var view = new View();
        using var registration = mode == "absent" ? null : session.AttachView(view, mode != "hidden");
        await Ready(session, client);
        Assert.IsTrue(session.State.Current.IsReady);
        Assert.AreEqual(HandySyncConnectionPhase.Connected, session.State.Current.ConnectionPhase);
        Assert.AreEqual(0, view.States.Count);
        if (failureStatus) Assert.IsTrue(session.RetainDisconnectFailureStatus(client, session.HandyGeneration, "Handy error; see log"));
        var reports = 0;
        var reporter = new Reporter(_ =>
        {
            reports++;
            Assert.IsTrue(session.State.Current.IsDisconnectPending, "Pending facts must precede diagnostic reporting.");
            Assert.IsFalse(session.State.Current.IsReady);
            Assert.AreEqual(HandySyncConnectionPhase.Disconnecting, session.State.Current.ConnectionPhase);
        });
        session.State.Changed += state =>
        {
            if (state.ConnectionPhase == HandySyncConnectionPhase.Disconnected && !session.HandyDisconnecting) completed.TrySetResult();
        };
        var disconnect = session.DisconnectDeviceAsync(reporter, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20));
        try
        {
            await stopStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.IsFalse(session.State.Current.IsReady);
            Assert.AreEqual(HandySyncConnectionPhase.Disconnecting, session.State.Current.ConnectionPhase);
            Assert.IsFalse(await disconnect.WaitAsync(TimeSpan.FromSeconds(3)));
            var pending = session.State.Current;
            Assert.IsTrue(pending.IsDisconnectPending);
            Assert.IsFalse(pending.CanConnect || pending.CanDisconnect || pending.CanEditOffset || pending.CanEditStroke);
            Assert.AreEqual(failureStatus ? "Handy error; see log" : "Disconnect pending; waiting for in-flight request", pending.Status);
            Assert.IsFalse(transport.Disposed.Task.IsCompleted);
            Assert.AreEqual(0, session.DeviceCommandGate.CurrentCount);
            Assert.AreEqual(0, view.States.Count);
            release.TrySetResult();
            await Task.WhenAll(transport.Disposed.Task, completed.Task).WaitAsync(TimeSpan.FromSeconds(3));
            var final = session.State.Current;
            Assert.IsFalse(final.IsReady || final.IsDisconnectPending || session.HandyDisconnecting);
            Assert.AreEqual(HandySyncConnectionPhase.Disconnected, final.ConnectionPhase);
            Assert.IsTrue(final.CanConnect && final.CanEditOffset && final.CanEditStroke);
            Assert.AreEqual(failureStatus ? "Handy error; see log" : "Idle", final.Status);
            Assert.IsNull(session.DisconnectCompletionStatus);
            Assert.AreEqual(1, session.DeviceCommandGate.CurrentCount);
            Assert.AreEqual(1, reports);
            context.Drain();
            if (mode is "queued" or "hidden")
            {
                Assert.AreEqual(final, view.States[^1]);
                Assert.IsTrue(view.States.Any(state => state.IsReady));
                Assert.IsTrue(view.States.Any(state => state.IsDisconnectPending));
                Assert.IsTrue(view.States.Where(state => state.IsDisconnectPending).All(state =>
                    state.ConnectionPhase == HandySyncConnectionPhase.Disconnecting && !state.IsReady && !state.CanConnect));
            }
            else Assert.AreEqual(0, view.States.Count);
        }
        finally { release.TrySetResult(); }
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow("stop-error")]
    [DataRow("stop-budget")]
    [DataRow("request-timeout")]
    public void ReportingFailureCannotPreventImmediateOrDeferredCompletion(string scenario) => Task.Run(async () =>
    {
        var retained = scenario != "stop-error";
        var release = Signal();
        var completed = Signal();
        using var transport = new StopTransport(async () =>
        {
            if (retained) { await release.Task; return Json(); }
            throw new HttpRequestException("synthetic stop failure");
        });
        using var client = new HandyApiClient("key", transport,
            controlRequestTimeout: scenario == "request-timeout" ? TimeSpan.FromMilliseconds(20) : TimeSpan.FromSeconds(10));
        using var session = Create(new Host());
        await Ready(session, client);
        session.State.Changed += state =>
        {
            if (state.ConnectionPhase == HandySyncConnectionPhase.Disconnected) completed.TrySetResult();
        };
        var reporter = new Reporter(_ =>
        {
            Assert.IsFalse(session.State.Current.IsReady);
            Assert.AreEqual(retained, session.State.Current.IsDisconnectPending);
            throw new InvalidOperationException("synthetic reporting failure");
        });
        try
        {
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                session.DisconnectDeviceAsync(reporter, TimeSpan.FromMilliseconds(20),
                    scenario == "request-timeout" ? TimeSpan.FromSeconds(2) : TimeSpan.FromMilliseconds(20)));
            if (retained)
            {
                Assert.IsTrue(session.State.Current.IsDisconnectPending);
                Assert.IsFalse(transport.Disposed.Task.IsCompleted);
                Assert.AreEqual(0, session.DeviceCommandGate.CurrentCount);
            }
            release.TrySetResult();
            await Task.WhenAll(transport.Disposed.Task, completed.Task).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.IsFalse(session.State.Current.IsDisconnectPending || session.State.Current.IsReady);
            Assert.IsTrue(session.State.Current.CanConnect);
            Assert.AreEqual(1, session.DeviceCommandGate.CurrentCount);
        }
        finally { release.TrySetResult(); }
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void DrainDiagnosticSeesPendingStateAndCannotPreventDeferredCleanup() => Task.Run(async () =>
    {
        using var transport = new StopTransport(() => Task.FromResult(Json()));
        using var client = new HandyApiClient("key", transport);
        var host = new Host();
        using var session = Create(host);
        await Ready(session, client);
        var completed = Signal();
        session.State.Changed += state =>
        {
            if (state.ConnectionPhase == HandySyncConnectionPhase.Disconnected) completed.TrySetResult();
        };
        host.OnLog = message =>
        {
            if (!message.StartsWith("Disconnect drain exceeded", StringComparison.Ordinal)) return;
            Assert.IsTrue(session.State.Current.IsDisconnectPending);
            throw new InvalidOperationException("synthetic reporting failure");
        };
        await session.DeviceCommandGate.WaitAsync();
        try
        {
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => session.DisconnectDeviceAsync(
                new Reporter(_ => Assert.Fail("Stop should succeed.")), TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20)));
            Assert.IsTrue(session.State.Current.IsDisconnectPending);
            Assert.IsFalse(transport.Disposed.Task.IsCompleted);
        }
        finally { session.DeviceCommandGate.Release(); }
        await Task.WhenAll(transport.Disposed.Task, completed.Task).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.IsFalse(session.State.Current.IsDisconnectPending);
        Assert.IsTrue(session.State.Current.CanConnect);
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void RetainedFailureCannotOverwriteOrLeakIntoANewerClient() => Task.Run(async () =>
    {
        using var firstTransport = new StopTransport(() => Task.FromResult(Json()));
        using var secondTransport = new StopTransport(() => Task.FromResult(Json()));
        using var first = new HandyApiClient("first", firstTransport);
        using var second = new HandyApiClient("second", secondTransport);
        using var session = Create(new Host());
        await Ready(session, first);
        var oldGeneration = session.HandyGeneration;
        Assert.IsTrue(session.RetainDisconnectFailureStatus(first, oldGeneration, "old failure"));
        await Ready(session, second);
        var current = session.State.Current;
        Assert.IsNull(session.DisconnectCompletionStatus);
        Assert.IsFalse(session.RetainDisconnectFailureStatus(first, session.HandyGeneration, "late failure"));
        Assert.IsFalse(session.RetainDisconnectFailureStatus(second, oldGeneration, "late failure"));
        Assert.AreSame(current, session.State.Current);
        await session.DisconnectHandyAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual("Idle", session.State.Current.Status);
    }).GetAwaiter().GetResult();

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static HttpResponseMessage Json() => new(HttpStatusCode.OK) { Content = new StringContent("{}") };
    private static HandySyncSessionController Create(Host host, IHandySyncSessionDispatcher? dispatcher = null) =>
        new(host, new(), _ => throw new AssertFailedException("No factory work expected."), dispatcher);
    private static async Task Ready(HandySyncSessionController session, HandyApiClient client)
    {
        var script = new Funscript();
        script.ReplaceActionsAtomically([new(0, 0), new(1000, 100)]);
        session.SelectScript(script, "selected");
        session.ReplaceHandyClient(client);
        session.InstalledScriptClient = client;
        session.InstalledScriptVersion = session.ScriptVersion;
        Assert.AreEqual(session.ScriptVersion, await session.CompleteDevicePreparationAsync(client));
    }
    private sealed class StopTransport(Func<Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public TaskCompletionSource Disposed { get; } = Signal();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send();
        protected override void Dispose(bool disposing) { if (disposing) Disposed.TrySetResult(); base.Dispose(disposing); }
    }
    private sealed class Reporter(Action<Exception> report) : IHandyDisconnectHost
    {
        public void ReportDisconnectFailure(Exception error) => report(error);
    }
    private sealed class QueuedContext(bool ended) : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _pending = new();
        public override void Post(SendOrPostCallback callback, object? state)
        {
            if (ended) throw new InvalidOperationException("Delivery has ended.");
            _pending.Enqueue((callback, state));
        }
        public void Drain() { while (_pending.TryDequeue(out var item)) item.Callback(item.State); }
    }
    private sealed class View : IHandySyncSessionView
    {
        public List<HandySyncSessionViewState> States { get; } = [];
        public void OnSessionStateChanged(HandySyncSessionViewState state) => States.Add(state);
        public void OnSessionLogMessage(string message) { }
    }
    private sealed class Host : IHandySyncSessionHost
    {
        public AppSettings Settings { get; } = new();
        public bool IsClosing => false;
        public CancellationToken LifetimeCancellation => CancellationToken.None;
        public Action<string>? OnLog { get; set; }
        public void Post(Action callback) => throw new AssertFailedException("No form dispatcher expected.");
        public void Log(string message) => OnLog?.Invoke(message);
    }
}
