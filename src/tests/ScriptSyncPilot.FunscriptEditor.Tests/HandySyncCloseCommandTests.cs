using System.Collections.Concurrent;
using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncCloseCommandTests
{
    [TestMethod]
    public void FailedSaveRestoresAdmissionBeforeReturningAndRetryUsesFreshInputs() => Task.Run(async () =>
    {
        var host = new Host();
        using var transport = new Transport();
        using var client = Client(transport);
        var saves = 0;
        using var session = Create(host, _ => { if (++saves == 1) throw new SettingsException("Synthetic failure."); });
        session.ReplaceHandyClient(client);
        HandySyncTestSession.Ready(session);
        var failed = await session.RequestCloseAsync(Preferences(), "first", "first-pipe");
        Assert.IsFalse(failed.ShouldClose || failed.AlreadyRequested);
        Assert.AreEqual("Settings not saved: Synthetic failure.", failed.SettingsError);
        Assert.AreEqual("Settings not saved; see log", session.State.Current.Status);
        Assert.IsFalse(session.IsClosing || session.AllowClose || session.LifetimeCts.IsCancellationRequested);
        Assert.IsTrue(session.PlaybackReady && session.State.Current.CanDisconnect);
        Assert.AreSame(client, session.Handy);
        Assert.AreEqual(0, transport.Stops);
        session.AcceptOffset(230);
        var retried = await session.RequestCloseAsync(Preferences() with { MinimalWindowX = 90 }, "retry", "retry-pipe");
        Assert.IsTrue(retried.ShouldClose);
        Assert.IsNull(retried.SettingsError);
        Assert.AreEqual(2, saves);
        Assert.AreEqual("retry", host.Settings.ConnectionKey);
        Assert.AreEqual("retry-pipe", host.Settings.MpvIpcPipe);
        Assert.AreEqual(230, host.Settings.DeviceOffsetMs);
        Assert.AreEqual(90, host.Settings.MinimalWindowX);
        Assert.AreEqual(1, transport.Stops);
        Assert.IsTrue(session.AllowClose && session.LifetimeCts.IsCancellationRequested);
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow("save")]
    [DataRow("rollback")]
    public void ReentrantCloseCannotPrepareOrSaveAnotherAttempt(string phase) => Task.Run(async () =>
    {
        var host = new Host();
        var saves = 0;
        HandySyncSessionController? session = null;
        Task<HandySyncCloseResult>? nested = null;
        using (session = Create(host, _ =>
        {
            saves++;
            if (phase == "save") nested = session!.RequestCloseAsync(Preferences(), "nested", "nested-pipe");
            else throw new SettingsException("Synthetic failure.");
        }))
        {
            session.State.Changed += state =>
            {
                if (phase == "rollback" && !state.IsClosing && state.Status == "Settings not saved; see log")
                    nested = session.RequestCloseAsync(Preferences(), "nested", "nested-pipe");
            };
            var result = await session.RequestCloseAsync(Preferences(), "original", "original-pipe");
            Assert.IsNotNull(nested);
            var duplicate = await nested;
            Assert.IsTrue(duplicate.AlreadyRequested);
            Assert.IsFalse(duplicate.ShouldClose);
            Assert.IsNull(duplicate.SettingsError);
            Assert.AreEqual(1, saves);
            Assert.AreEqual("original", host.Settings.ConnectionKey);
            Assert.AreEqual("original-pipe", host.Settings.MpvIpcPipe);
            Assert.AreEqual(phase == "save", result.ShouldClose);
        }
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void ConcurrentCloseWhileSavingRejectsNewInputsWithoutAnotherSave() => Task.Run(async () =>
    {
        var host = new Host();
        var started = Signal();
        using var release = new ManualResetEventSlim();
        var saves = 0;
        using var session = Create(host, _ =>
        {
            Interlocked.Increment(ref saves);
            started.TrySetResult();
            Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(3)));
        });
        var first = Task.Run(() => session.RequestCloseAsync(Preferences(), "first", "first-pipe"));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var duplicate = await session.RequestCloseAsync(Preferences(), "second", "second-pipe");
            Assert.IsTrue(duplicate.AlreadyRequested);
            Assert.IsFalse(duplicate.ShouldClose);
            Assert.AreEqual(1, saves);
            Assert.AreEqual("first", host.Settings.ConnectionKey);
        }
        finally { release.Set(); }
        Assert.IsTrue((await first.WaitAsync(TimeSpan.FromSeconds(3))).ShouldClose);
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void UnreadableStartupSkipsWriterAndStillClosesThroughSession() => Task.Run(async () =>
    {
        var host = new Host();
        using var session = Create(host, _ => Assert.Fail("Unreadable settings must never be overwritten."), canSave: false);
        session.AcceptOffset(170);
        var result = await session.RequestCloseAsync(Preferences(), "edited", "edited-pipe");
        Assert.IsTrue(result.ShouldClose);
        Assert.IsNull(result.SettingsError);
        Assert.AreEqual(170, host.Settings.DeviceOffsetMs);
        Assert.IsTrue(host.Logs.Contains("Settings were not saved because the existing settings could not be loaded."));
        Assert.IsTrue(session.AllowClose && session.LifetimeCts.IsCancellationRequested);
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void SavePrecedesStopAndPendingStopRejectsDuplicateClose() => Task.Run(async () =>
    {
        var host = new Host();
        var saved = false;
        var saves = 0;
        using var transport = new Transport(block: true, beforeStop: () => Assert.IsTrue(saved));
        using var client = Client(transport);
        HandySyncSessionController? session = null;
        using (session = Create(host, _ =>
        {
            saves++;
            Assert.IsTrue(session!.IsClosing);
            Assert.IsFalse(session.LifetimeCts.IsCancellationRequested);
            Assert.IsFalse(session.State.Current.CanConnect || session.State.Current.CanDisconnect || session.State.Current.CanAttach);
            saved = true;
        }))
        {
            session.ReplaceHandyClient(client);
            HandySyncTestSession.Ready(session);
            var close = session.RequestCloseAsync(Preferences(), "original", "original-pipe");
            try
            {
                await transport.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Assert.IsFalse(close.IsCompleted || session.AllowClose);
                Assert.AreEqual(0, session.DeviceCommandGate.CurrentCount);
                var duplicate = await session.RequestCloseAsync(Preferences(), "duplicate", "duplicate-pipe");
                Assert.IsTrue(duplicate.AlreadyRequested);
                Assert.AreEqual(1, saves);
                Assert.AreEqual("original", host.Settings.ConnectionKey);
            }
            finally { transport.Release.TrySetResult(); }
            Assert.IsTrue((await close.WaitAsync(TimeSpan.FromSeconds(3))).ShouldClose);
            Assert.IsTrue(session.AllowClose);
            Assert.AreEqual(1, transport.Stops);
            Assert.AreEqual(1, transport.Disposals);
            Assert.AreEqual(1, session.DeviceCommandGate.CurrentCount);
            Assert.IsTrue((await session.RequestCloseAsync(Preferences(), "late", "late-pipe")).ShouldClose);
            Assert.AreEqual(1, saves);
        }
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void CleanupAndDiagnosticFailureStillPermitFinalWindowClose() => Task.Run(async () =>
    {
        var host = new Host { OnLog = _ => throw new InvalidOperationException("Synthetic reporting failure.") };
        using var transport = new Transport(fail: true);
        using var client = Client(transport);
        using var session = Create(host, _ => { });
        session.ReplaceHandyClient(client);
        HandySyncTestSession.Ready(session);
        var result = await session.RequestCloseAsync(Preferences(), "key", "pipe");
        Assert.IsTrue(result.ShouldClose && session.AllowClose);
        Assert.IsNull(result.SettingsError);
        Assert.AreEqual(1, transport.Stops);
        Assert.AreEqual(1, transport.Disposals);
        Assert.AreEqual(1, session.DeviceCommandGate.CurrentCount);
    }).GetAwaiter().GetResult();

    private static HandySyncSessionController Create(Host host, Action<AppSettings> save, bool canSave = true) =>
        new(host, new(), _ => throw new AssertFailedException(),
            settingsPersistence: new(host.Settings, save), settingsCanBeSaved: canSave);
    private static HandySyncUiPreferences Preferences() => new(1, 2, true, SegmentSpeedScaleMode.FitToScript, 0, 400);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static HandyApiClient Client(HttpMessageHandler handler) => new("synthetic", handler, new Uri("https://example.invalid/api/"));
    private sealed class Host : IHandySyncSessionHost
    {
        public AppSettings Settings { get; } = new();
        public ConcurrentQueue<string> Logs { get; } = new();
        public Action<string>? OnLog { get; init; }
        public void Log(string message) { Logs.Enqueue(message); OnLog?.Invoke(message); }
    }
    private sealed class Transport(bool block = false, bool fail = false, Action? beforeStop = null) : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = Signal();
        public TaskCompletionSource Release { get; } = Signal();
        public int Stops;
        public int Disposals;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.AreEqual("/api/hssp/stop", request.RequestUri!.AbsolutePath);
            beforeStop?.Invoke();
            Interlocked.Increment(ref Stops);
            Started.TrySetResult();
            if (block) await Release.Task;
            return new(fail ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) Interlocked.Increment(ref Disposals);
            base.Dispose(disposing);
        }
    }
}
