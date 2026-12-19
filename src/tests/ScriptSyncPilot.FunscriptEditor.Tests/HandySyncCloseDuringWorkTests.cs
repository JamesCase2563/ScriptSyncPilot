using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncCloseDuringWorkTests
{
    [TestMethod]
    public void CloseCancelsActivePipeAttachmentBeforeTheTransitionDeadline() => Task.Run(async () =>
    {
        using var fixture = new Fixture();
        var attach = fixture.Session.AttachMpvAsync($"ssp-close-missing-{Guid.NewGuid():N}");
        Assert.IsFalse(attach.IsCompleted);
        Assert.IsNotNull(fixture.Session.Mpv);
        var timer = Stopwatch.StartNew();
        var result = await fixture.Close().WaitAsync(TimeSpan.FromSeconds(3));
        try { await attach.WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (OperationCanceledException) when (attach.IsCanceled) { }
        Assert.IsTrue(timer.Elapsed < TimeSpan.FromSeconds(1.5), "Attachment cancellation must release the transition before its two-second shutdown deadline.");
        Assert.IsTrue(result.ShouldClose);
        Assert.IsNull(fixture.Session.Mpv);
        Assert.IsFalse(fixture.Session.State.Current.IsAttached);
        Assert.AreEqual(1, fixture.Saves);
        Assert.AreEqual(1, fixture.Probe.Requests.Count(path => path == "/api/hssp/stop"));
        Assert.IsFalse(fixture.Logs.Any(message => message.Contains("Attached to mpv", StringComparison.Ordinal)));
        fixture.Session.Dispose();
        await fixture.Session.DisposalCompleted.WaitAsync(TimeSpan.FromSeconds(3));
        fixture.AssertFinalized();
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CloseDuringInitialConnectionSetupNeverPromotesLateReadiness(bool failLate) => Task.Run(async () =>
    {
        using var fixture = new Fixture("/api/hssp/setup", failLate, startDisconnected: true);
        var connect = fixture.Session.ConnectHandyAsync("synthetic");
        await fixture.Probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.IsNull(fixture.Session.InstalledScriptClient);
        Assert.IsFalse(fixture.Session.PlaybackReady);
        Assert.IsTrue((await fixture.Close().WaitAsync(TimeSpan.FromSeconds(3))).ShouldClose);
        Assert.IsFalse(await connect.WaitAsync(TimeSpan.FromSeconds(3)));
        fixture.AssertRetained();
        await fixture.ReleaseAndFinalize();
        Assert.IsNull(fixture.Session.InstalledScriptClient);
        Assert.IsFalse(fixture.Probe.Requests.Any(path => path.EndsWith("/play") || path.EndsWith("/synctime")));
        Assert.IsFalse(fixture.Logs.Any(message => message.StartsWith("Handy error:", StringComparison.Ordinal)));
        fixture.AssertFinalized(expectStop: false);
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow("upload", false)]
    [DataRow("upload", true)]
    [DataRow("setup", false)]
    [DataRow("setup", true)]
    public void CloseDuringReplacementRetainsTransportAndRejectsLateInstallationOrResume(string stage, bool failLate) => Task.Run(async () =>
    {
        var heldPath = stage == "upload" ? "/api/hosting/v2/upload" : "/api/hssp/setup";
        using var fixture = new Fixture(heldPath, failLate);
        var player = new MpvSession();
        typeof(MpvSession).GetProperty(nameof(MpvSession.IsPaused))!.SetValue(player, false);
        typeof(MpvSession).GetProperty(nameof(MpvSession.Speed))!.SetValue(player, 1d);
        fixture.Session.Mpv = player;
        var replacement = fixture.Session.LoadScript("replacement")!;
        await fixture.Probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var result = await fixture.Close().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.IsTrue(result.ShouldClose);
        Assert.AreEqual("replacement", fixture.Settings.LastScriptPath);
        await replacement.SetupCompletion.WaitAsync(TimeSpan.FromSeconds(3));
        fixture.AssertRetained();
        await fixture.ReleaseAndFinalize();
        Assert.IsFalse(fixture.Session.PlaybackReady || fixture.Session.State.Current.IsReady);
        Assert.IsNull(fixture.Session.InstalledScriptClient);
        Assert.IsFalse(fixture.Probe.Requests.Any(path => path.EndsWith("/play") || path.EndsWith("/synctime")));
        if (stage == "upload") Assert.IsFalse(fixture.Probe.Requests.Any(path => path.EndsWith("/setup")));
        Assert.IsFalse(fixture.Logs.Any(message => message.StartsWith("Could not push new script", StringComparison.Ordinal)));
        fixture.AssertStopAfterHeldRequest();
        fixture.AssertFinalized();
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void CloseCancelsDebouncedOrInflightWritesWithoutLateConfirmation(bool stroke, bool inflight) => Task.Run(async () =>
    {
        var endpoint = stroke ? "/api/slider/stroke" : "/api/hstp/offset";
        using var fixture = new Fixture(inflight ? endpoint : null);
        if (stroke) fixture.Session.SetStrokeRange(20, 80);
        else fixture.Session.SetOffset(170);
        if (inflight) await fixture.Probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var result = await fixture.Close().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.IsTrue(result.ShouldClose);
        Assert.AreEqual(stroke ? 20 : 170, stroke ? fixture.Settings.StrokeMinPercent : fixture.Settings.DeviceOffsetMs);
        Assert.IsNull(fixture.Session.OffsetWriteCts);
        Assert.IsNull(fixture.Session.StrokeWriteCts);
        if (inflight)
        {
            fixture.AssertRetained();
            await fixture.ReleaseAndFinalize();
            Assert.AreEqual(1, fixture.Probe.Requests.Count(path => path == endpoint));
            fixture.AssertStopAfterHeldRequest();
        }
        else
        {
            fixture.Session.Dispose();
            await fixture.Session.DisposalCompleted.WaitAsync(TimeSpan.FromSeconds(3));
            await Task.Delay(250); // A canceled debounce must not start after final disposal.
            Assert.IsFalse(fixture.Probe.Requests.Any(path => path == endpoint));
        }
        Assert.IsFalse(fixture.Logs.Any(message => message.StartsWith("Device offset applied:", StringComparison.Ordinal)
            || message.StartsWith("Device stroke applied:", StringComparison.Ordinal)));
        Assert.AreEqual(1, fixture.Probe.Requests.Count(path => path == "/api/hssp/stop"));
        fixture.AssertFinalized();
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void NoncooperativeFinalStopReturnsByCallerBudgetAndRetainsOwnership() => Task.Run(async () =>
    {
        using var fixture = new Fixture("/api/hssp/stop");
        var timer = Stopwatch.StartNew();
        var close = fixture.Close();
        await fixture.Probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var duplicate = await fixture.Session.RequestCloseAsync(Preferences(), "duplicate", "duplicate-pipe");
        Assert.IsTrue(duplicate.AlreadyRequested);
        Assert.IsTrue((await close.WaitAsync(TimeSpan.FromSeconds(3))).ShouldClose);
        Assert.IsTrue(timer.Elapsed >= TimeSpan.FromSeconds(1.5));
        Assert.IsTrue(timer.Elapsed < TimeSpan.FromSeconds(3), "The caller must not await the ten-second HTTP budget or an uncooperative transport.");
        fixture.AssertRetained();
        await fixture.ReleaseAndFinalize();
        Assert.AreEqual(1, fixture.Probe.Requests.Count(path => path == "/api/hssp/stop"));
        fixture.AssertFinalized();
    }).GetAwaiter().GetResult();

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static HandySyncUiPreferences Preferences() => new(null, null, true, SegmentSpeedScaleMode.FitToScript, 0, 400);
    private static Funscript Script()
    {
        var script = new Funscript();
        script.ReplaceActionsAtomically([new(0, 20), new(1000, 80)]);
        return script;
    }
    private sealed class Fixture : IDisposable
    {
        public AppSettings Settings { get; } = new();
        public ConcurrentQueue<string> Logs { get; } = new();
        public Probe Probe { get; }
        public Transport Device { get; }
        public Transport Hosting { get; }
        public HandyApiClient Client { get; }
        public HandySyncSessionController Session { get; }
        public int Saves;
        private readonly TaskCompletionSource _teardown = Signal();

        public Fixture(string? heldPath = null, bool failLate = false, bool startDisconnected = false)
        {
            Probe = new(heldPath, failLate);
            Device = new(Probe, "device");
            Hosting = new(Probe, "hosting");
            Client = new("synthetic", Device, new Uri("https://example.invalid/api/"), Hosting);
            Session = new(Settings, Logs.Enqueue, new(), _ => startDisconnected ? Client : throw new AssertFailedException(),
                loadScript: _ => Script(), disconnectDrainTimeout: TimeSpan.FromMilliseconds(20),
                settingsPersistence: new(Settings, _ => { Saves++; Probe.Events.Enqueue("save"); }));
            Session.SelectScript(Script(), "original");
            if (!startDisconnected)
            {
                Session.ReplaceHandyClient(Client);
                Session.DeviceControlsSupported = true;
                Session.HasDeviceSlider = true;
                HandySyncTestSession.Ready(Session);
            }
            Session.State.Changed += state =>
            {
                if (state.ConnectionPhase == HandySyncConnectionPhase.Disconnected) _teardown.TrySetResult();
            };
        }
        public Task<HandySyncCloseResult> Close() => Session.RequestCloseAsync(Preferences(), "key", "pipe");
        public void AssertRetained()
        {
            Assert.IsTrue(Session.AllowClose && Session.IsClosing && Session.State.Current.IsDisconnectPending);
            Assert.IsFalse(Session.PlaybackReady);
            Assert.AreEqual(1, Saves);
            Assert.AreEqual(0, Session.DeviceCommandGate.CurrentCount);
            Assert.AreEqual(0, Device.Disposals + Hosting.Disposals);
        }
        public async Task ReleaseAndFinalize()
        {
            Session.Dispose();
            Assert.IsFalse(Session.DisposalCompleted.IsCompleted);
            Probe.Release.TrySetResult();
            await Task.WhenAll(Session.DisposalCompleted, _teardown.Task, Device.Disposed.Task, Hosting.Disposed.Task)
                .WaitAsync(TimeSpan.FromSeconds(3));
        }
        public void AssertStopAfterHeldRequest()
        {
            var events = Probe.Events.ToArray();
            var settled = Array.IndexOf(events, "end:" + Probe.HeldPath);
            var finalStop = Array.LastIndexOf(events, "begin:/api/hssp/stop");
            Assert.IsTrue(settled >= 0 && settled < finalStop, "Final stop must wait for retained transport settlement.");
        }
        public void AssertFinalized(bool expectStop = true)
        {
            Assert.AreEqual(1, Saves);
            Assert.AreEqual(1, Device.Disposals);
            Assert.AreEqual(1, Hosting.Disposals);
            Assert.AreEqual(1, Probe.MaximumActive);
            var events = Probe.Events.ToArray();
            var lastOperation = Array.LastIndexOf(events, "end:" + (expectStop ? "/api/hssp/stop" : Probe.HeldPath));
            Assert.IsTrue(lastOperation >= 0 && lastOperation < Array.IndexOf(events, "dispose:device"));
            Assert.IsTrue(lastOperation < Array.IndexOf(events, "dispose:hosting"));
            Assert.IsTrue(Array.IndexOf(events, "save") < Array.IndexOf(events, "dispose:device"));
            if (expectStop) Assert.IsTrue(Array.IndexOf(events, "save") < Array.LastIndexOf(events, "begin:/api/hssp/stop"));
            else Assert.IsFalse(Probe.Requests.Any(path => path.EndsWith("/stop")), "No installed client was recorded before cancellation; preserve the existing stop admission rule.");
            Assert.IsFalse(Session.State.Current.IsReady || Session.State.Current.IsDisconnectPending);
            Assert.ThrowsException<ObjectDisposedException>(() => Session.DeviceCommandGate.Wait(0));
        }
        public void Dispose()
        {
            Probe.Release.TrySetResult();
            Session.Dispose();
            Session.DisposalCompleted.Wait(TimeSpan.FromSeconds(3));
            Client.Dispose();
        }
    }
    private sealed class Probe(string? heldPath, bool failLate)
    {
        public string? HeldPath { get; } = heldPath;
        public bool FailLate { get; } = failLate;
        public TaskCompletionSource Started { get; } = Signal();
        public TaskCompletionSource Release { get; } = Signal();
        public ConcurrentQueue<string> Requests { get; } = new();
        public ConcurrentQueue<string> Events { get; } = new();
        public int Active;
        public int MaximumActive;
        public int Held;
    }
    private sealed class Transport(Probe probe, string name) : HttpMessageHandler
    {
        public int Disposals;
        public TaskCompletionSource Disposed { get; } = Signal();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            probe.Requests.Enqueue(path);
            probe.Events.Enqueue("begin:" + path);
            probe.MaximumActive = Math.Max(probe.MaximumActive, Interlocked.Increment(ref probe.Active));
            try
            {
                if (path == probe.HeldPath && Interlocked.CompareExchange(ref probe.Held, 1, 0) == 0)
                {
                    probe.Started.TrySetResult();
                    await probe.Release.Task.ConfigureAwait(false); // Deliberately ignores HTTP/lifecycle cancellation.
                    if (probe.FailLate) throw new HttpRequestException("Synthetic late transport failure.");
                }
                var json = path switch
                {
                    "/api/connected" => "{\"result\":{\"connected\":true}}",
                    "/api/info" => "{\"result\":{\"fw_version\":\"4.3.0\",\"fw_status\":0}}",
                    "/api/servertime" => $"{{\"server_time\":{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}}}",
                    "/api/capabilities" => "{\"result\":{\"slider\":0}}",
                    "/api/hstp/offset" => "{\"result\":{\"offset\":0}}",
                    "/api/hosting/v2/upload" => "{\"url\":\"https://example.invalid/script.csv\"}",
                    "/api/slider/stroke" => "{\"result\":{\"min\":0.2,\"max\":0.8}}",
                    _ => "{\"result\":{}}"
                };
                return new(HttpStatusCode.OK) { Content = new StringContent(json) };
            }
            finally { probe.Events.Enqueue("end:" + path); Interlocked.Decrement(ref probe.Active); }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { Interlocked.Increment(ref Disposals); probe.Events.Enqueue("dispose:" + name); Disposed.TrySetResult(); }
            base.Dispose(disposing);
        }
    }
}
