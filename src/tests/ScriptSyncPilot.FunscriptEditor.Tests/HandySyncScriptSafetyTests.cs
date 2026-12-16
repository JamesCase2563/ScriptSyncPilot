using System.Collections.Concurrent;
using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncScriptSafetyTests
{
    [DataTestMethod]
    [DataRow("success")]
    [DataRow("upload-failure")]
    [DataRow("setup-failure")]
    [DataRow("replaced-client")]
    [DataRow("no-script")]
    public void ConnectionCompletionCatchesUpSelectionMadeAfterInitialInstallation(string scenario) => Task.Run(async () =>
    {
        var uploads = 0;
        var setups = 0;
        using var device = new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/setup"))
            {
                Interlocked.Increment(ref setups);
                if (scenario == "setup-failure") throw new HttpRequestException("synthetic setup failure");
            }
            return Task.FromResult(Json("{}"));
        });
        using var hosting = new Handler((_, _) =>
        {
            Interlocked.Increment(ref uploads);
            if (scenario == "upload-failure") throw new HttpRequestException("synthetic upload failure");
            return Task.FromResult(Json("{\"url\":\"https://example.invalid/script.csv\"}"));
        });
        using var client = new HandyApiClient("key", device, hostingHandler: hosting);
        using var newer = new HandyApiClient("newer");
        using var session = Create(new Host());
        session.ReplaceHandyClient(client);
        if (scenario == "no-script")
        {
            Assert.IsNull(await session.CompleteDevicePreparationAsync(client).WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.AreEqual(0, uploads);
            Assert.IsFalse(session.PlaybackReady);
            return;
        }

        // This is the boundary after PrepareDeviceAsync installed the original
        // selection, but before connection completion has established readiness.
        session.SelectScript(Script(), "original");
        session.InstalledScriptClient = client;
        session.InstalledScriptVersion = session.ScriptVersion;
        Assert.IsFalse(session.PlaybackReady);
        var late = session.LoadScript("late selection")!;
        Assert.IsTrue(late.SetupCompletion.IsCompletedSuccessfully, "An unprepared client has no independent replacement running.");
        if (scenario == "replaced-client")
        {
            session.ReplaceHandyClient(newer);
            session.InstalledScriptClient = newer;
            session.InstalledScriptVersion = late.Version;
            Assert.IsTrue(session.CompleteDevicePreparation(newer));
            var before = session.State.Current;
            Assert.IsNull(await session.CompleteDevicePreparationAsync(client).WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.AreSame(before, session.State.Current);
            Assert.IsTrue(session.PlaybackReady);
            Assert.AreEqual(0, uploads);
            return;
        }
        var completion = session.CompleteDevicePreparationAsync(client);
        if (scenario != "success")
        {
            await Assert.ThrowsExceptionAsync<HandyApiException>(() => completion);
            Assert.IsFalse(session.PlaybackReady);
            Assert.AreNotEqual(late.Version, session.InstalledScriptVersion);
        }
        else
        {
            Assert.AreEqual(late.Version, await completion.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.IsTrue(session.PlaybackReady);
            Assert.AreEqual(late.Version, session.InstalledScriptVersion);
            Assert.AreEqual("Handy ready", session.State.Current.Status);
        }
        Assert.AreEqual(late.Path, session.SelectedScriptPath);
        Assert.AreEqual(1, uploads);
        Assert.AreEqual(scenario == "upload-failure" ? 0 : 1, setups);
        Assert.AreEqual(1, session.DeviceCommandGate.CurrentCount);
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SelectionDuringSetupCannotBecomeReadyUntilItsOwnSetupSucceeds(bool failLatest) => Task.Run(async () =>
    {
        var started = Signal();
        var release = Signal();
        var setups = 0;
        var host = new Host();
        using var device = new Handler(async (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/setup"))
            {
                if (Interlocked.Increment(ref setups) == 1)
                {
                    started.TrySetResult();
                    await release.Task;
                }
                else if (failLatest) throw new HttpRequestException("synthetic latest setup failure");
            }
            return Json("{}");
        });
        using var hosting = Hosting();
        using var client = new HandyApiClient("key", device, hostingHandler: hosting);
        using var session = Create(host);
        using var view = session.AttachView(host);
        Ready(session, client);
        var first = session.LoadScript("replacement")!;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var latest = session.LoadScript("latest")!;
        Assert.AreSame(first.SetupCompletion, latest.SetupCompletion);
        Assert.IsFalse(session.CompleteDevicePreparation(client));
        Assert.AreEqual("Handy connected; script not ready", session.State.Current.Status);
        Assert.IsFalse(session.PlaybackReady);
        release.TrySetResult();
        await latest.SetupCompletion.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(2, setups);
        Assert.AreEqual(!failLatest, session.PlaybackReady);
        Assert.IsTrue(host.States.Where(state => state.ScriptVersion == latest.Version && state.IsReady)
            .All(_ => !failLatest));
        if (failLatest) Assert.IsNull(session.Handy);
        else Assert.AreEqual(latest.Version, session.InstalledScriptVersion);
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OldClientSetupCompletionCannotOverwriteOrDisconnectAReadyReplacementClient(bool failOld) => Task.Run(async () =>
    {
        var started = Signal();
        var release = Signal();
        var plays = 0;
        using var oldDevice = new Handler(async (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/setup"))
            {
                started.TrySetResult();
                await release.Task;
                if (failOld) throw new HttpRequestException("synthetic stale setup failure");
            }
            return Json("{}");
        });
        using var newerDevice = new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/play")) Interlocked.Increment(ref plays);
            return Task.FromResult(Json("{}"));
        });
        using var hosting = Hosting();
        using var old = new HandyApiClient("old", oldDevice, hostingHandler: hosting);
        using var newer = new HandyApiClient("newer", newerDevice);
        var host = new Host();
        using var session = Create(host);
        Ready(session, old);
        var replacement = session.LoadScript("replacement")!;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        session.ReplaceHandyClient(newer);
        session.InstalledScriptClient = newer;
        session.InstalledScriptVersion = replacement.Version;
        Assert.IsTrue(session.CompleteDevicePreparation(newer));
        using var mpv = PlayingMpv();
        session.Mpv = mpv;
        session.PublishViewState();
        var before = session.State.Current;
        Assert.IsFalse(session.CompleteDevicePreparation(old));
        Assert.AreSame(before, session.State.Current);
        release.TrySetResult();
        await replacement.SetupCompletion.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreSame(newer, session.Handy);
        Assert.AreSame(newer, session.InstalledScriptClient);
        Assert.AreEqual(replacement.Version, session.InstalledScriptVersion);
        Assert.IsTrue(session.PlaybackReady);
        Assert.AreEqual(0, plays);
        Assert.IsFalse(host.Logs.Any(message => message.Contains("Could not push new script", StringComparison.Ordinal)));
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void CanceledSetupCannotRecordInstallationOrBePromotedToReady() => Task.Run(async () =>
    {
        using var cancellation = new CancellationTokenSource();
        using var device = new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/setup")) cancellation.Cancel();
            return Task.FromResult(Json("{}"));
        });
        using var hosting = Hosting();
        using var client = new HandyApiClient("key", device, hostingHandler: hosting);
        using var session = Create(new Host());
        Ready(session, client);
        var installed = session.InstalledScriptVersion;
        session.SelectScript(Script(), "new selection");
        try
        {
            await session.EnsureCurrentScriptInstalledAsync(client, cancellation.Token);
            Assert.Fail("Canceled setup must not complete installation.");
        }
        catch (OperationCanceledException) { }
        Assert.AreEqual(installed, session.InstalledScriptVersion);
        Assert.IsFalse(session.CompleteDevicePreparation(client));
        Assert.IsFalse(session.PlaybackReady);
        Assert.AreEqual(1, session.DeviceCommandGate.CurrentCount);
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow("before-resume-version")]
    [DataRow("before-resume-client")]
    [DataRow("queued-resume-version")]
    public void ResumeRetainsTheClientAndRevisionThatCompletedSetup(string scenario) => Task.Run(async () =>
    {
        var plays = 0;
        using var device = new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/play")) Interlocked.Increment(ref plays);
            return Task.FromResult(Json("{}"));
        });
        using var old = new HandyApiClient("old", device);
        using var newerDevice = new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/play")) Interlocked.Increment(ref plays);
            return Task.FromResult(Json("{}"));
        });
        using var newer = new HandyApiClient("newer", newerDevice);
        var host = new Host();
        using var session = Create(host);
        using var mpv = PlayingMpv();
        Ready(session, old);
        session.Mpv = mpv;
        var version = session.ScriptVersion;
        Task resume = Task.CompletedTask;
        if (scenario == "queued-resume-version")
        {
            await session.DeviceCommandGate.WaitAsync();
            resume = session.ResumeAfterScriptSetupAsync(old, version);
            Assert.IsFalse(resume.IsCompleted);
        }
        var current = scenario == "before-resume-client" ? newer : old;
        if (!ReferenceEquals(current, old)) session.ReplaceHandyClient(current);
        else session.SelectScript(Script(), "latest");
        session.InstalledScriptClient = current;
        session.InstalledScriptVersion = session.ScriptVersion;
        Assert.IsTrue(session.CompleteDevicePreparation(current));
        if (scenario == "queued-resume-version") session.DeviceCommandGate.Release();
        else resume = session.ResumeAfterScriptSetupAsync(old, version);
        await resume.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(0, plays);
        Assert.IsTrue(session.PlaybackReady);
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow("newer-sync")]
    [DataRow("newer-script")]
    [DataRow("newer-script-seek")]
    [DataRow("newer-script-sync")]
    public void LateFailedReplacementResumeCannotInvalidateNewerWork(string newerWork) => Task.Run(async () =>
    {
        var started = Signal();
        var release = Signal();
        var syncs = 0;
        var failureCommand = newerWork == "newer-script-sync" ? "/synctime" : "/play";
        using var device = new Handler(async (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/synctime")) Interlocked.Increment(ref syncs);
            if (path.EndsWith(failureCommand))
            {
                started.TrySetResult();
                await release.Task;
                throw new HttpRequestException("synthetic late resume failure");
            }
            return Json("{}");
        });
        using var client = new HandyApiClient("key", device);
        var host = new Host();
        using var session = Create(host);
        using var mpv = PlayingMpv();
        Ready(session, client);
        session.Mpv = mpv;
        var resume = newerWork switch
        {
            "newer-script-seek" => session.HandleMpvPositionChangedAsync(host, mpv, 10),
            "newer-script-sync" => session.SynchronizePlaybackAsync(host),
            _ => session.ResumeAfterScriptSetupAsync(client, session.ScriptVersion)
        };
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Task sync = Task.CompletedTask;
        if (newerWork == "newer-sync") sync = session.SynchronizePlaybackAsync(host);
        else
        {
            session.SelectScript(Script(), "latest");
            session.InstalledScriptVersion = session.ScriptVersion;
            Assert.IsTrue(session.CompleteDevicePreparation(client));
        }
        release.TrySetResult();
        await Task.WhenAll(resume, sync).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.IsTrue(session.PlaybackReady);
        Assert.AreEqual(newerWork is "newer-sync" or "newer-script-sync" ? 1 : 0, syncs);
        Assert.IsFalse(host.Logs.Any(message => message.Contains("failed", StringComparison.OrdinalIgnoreCase)));
    }).GetAwaiter().GetResult();

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Funscript Script() { var script = new Funscript(); script.ReplaceActionsAtomically([new(0, 50)]); return script; }
    private static void Ready(HandySyncSessionController session, HandyApiClient client)
    {
        session.SelectScript(Script(), "initial");
        session.ReplaceHandyClient(client);
        session.InstalledScriptClient = client;
        session.InstalledScriptVersion = session.ScriptVersion;
        Assert.IsTrue(session.CompleteDevicePreparation(client));
    }
    private static MpvSession PlayingMpv()
    {
        var mpv = new MpvSession();
        typeof(MpvSession).GetProperty(nameof(MpvSession.IsPaused))!.SetValue(mpv, false);
        typeof(MpvSession).GetProperty(nameof(MpvSession.Speed))!.SetValue(mpv, 1d);
        return mpv;
    }
    private static HandySyncSessionController Create(Host host)
    {
        var session = new HandySyncSessionController(host, new(), () => throw new AssertFailedException(),
            () => throw new AssertFailedException(), loadScript: _ => Script());
        session.AttachPlaybackHost(host);
        return session;
    }
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    private static Handler Hosting() => new((_, _) => Task.FromResult(Json("{\"url\":\"https://example.invalid/script.csv\"}")));
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }
    private sealed class Host : IHandySyncSessionHost, IHandyPlaybackHost, IHandySyncSessionView
    {
        public ConcurrentQueue<string> Logs { get; } = new();
        public List<HandySyncSessionViewState> States { get; } = [];
        public AppSettings Settings { get; } = new();
        public bool IsClosing => false;
        public CancellationToken LifetimeCancellation => CancellationToken.None;
        public void Post(Action callback) => throw new AssertFailedException("No form expected.");
        public void Log(string message) => Logs.Enqueue(message);
        public string MpvPipe => "test-pipe";
        public bool IsPlaybackClosing => false;
        public void OnMpvDurationChanged(MpvSession session, double seconds) { }
        public void OnMpvDisconnected(MpvSession session) { }
        public Task StopPlaybackDeviceAsync(HandyApiClient client) => throw new AssertFailedException();
        public long DeviceTimeMs(double positionSeconds) => (long)(positionSeconds * 1000);
        public long EstimatedServerTimeMs() => 0;
        public void SetPlaybackPosition(double seconds) { }
        public void SetPlaybackDuration(double seconds) { }
        public void OnSessionStateChanged(HandySyncSessionViewState state) => States.Add(state);
        public void OnSessionLogMessage(string message) { }
    }
}
