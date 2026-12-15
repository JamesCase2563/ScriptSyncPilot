using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncScriptWorkflowTests
{
    [TestMethod]
    public void OlderParsingCompletionCannotReplaceTheNewerSelection() => Task.Run(async () =>
    {
        using var parsing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var session = Create(path =>
        {
            if (path == "older") { parsing.Set(); Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(5))); }
            return Script();
        });
        var older = Task.Run(() => session.LoadScript("older"));
        try
        {
            Assert.IsTrue(parsing.Wait(TimeSpan.FromSeconds(3)));
            var newer = session.LoadScript("newer")!;
            release.Set();
            Assert.IsNull(await older.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.AreEqual(newer.Version, session.State.Current.ScriptVersion);
            Assert.AreEqual("newer", session.State.Current.ScriptPath);
            Assert.AreEqual(1L, session.ScriptVersion);
        }
        finally { release.Set(); }
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void NewSelectionDuringUploadSharesReplacementAndInstallsLatestRevisionWithoutAView() => Task.Run(async () =>
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var uploads = 0;
        var setups = 0;
        using var device = new Handler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/setup")) setups++;
            return Task.FromResult(Json("{}"));
        });
        using var hosting = new Handler(async (_, token) =>
        {
            if (Interlocked.Increment(ref uploads) == 1)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            return Json("{\"url\":\"https://example.invalid/script.csv\"}");
        });
        using var client = new HandyApiClient("key", device, hostingHandler: hosting);
        using var session = Create();
        Ready(session, client);
        var first = session.LoadScript("replacement")!;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var latest = session.LoadScript("latest")!;
        Assert.AreSame(first.SetupCompletion, latest.SetupCompletion);
        Assert.IsFalse(session.PlaybackReady);
        release.TrySetResult();
        await latest.SetupCompletion.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(2, uploads);
        Assert.AreEqual(1, setups);
        Assert.AreEqual(latest.Version, session.InstalledScriptVersion);
        Assert.AreEqual("latest", session.SelectedScriptPath);
        Assert.IsTrue(session.PlaybackReady);
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow("failure")]
    [DataRow("disconnect")]
    [DataRow("replacement-client")]
    public void FailedOrObsoleteReplacementCannotRestoreReadinessOrDisconnectANewerClient(string scenario) => Task.Run(async () =>
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var device = new Handler((_, _) => Task.FromResult(Json("{}")));
        using var hosting = new Handler(async (_, _) =>
        {
            started.TrySetResult();
            await release.Task; // Deliberately ignores cancellation to exercise late completion.
            throw new HttpRequestException("synthetic upload failure");
        });
        using var client = new HandyApiClient("key", device, hostingHandler: hosting);
        using var newer = new HandyApiClient("newer");
        using var session = Create();
        Ready(session, client);
        var selected = session.LoadScript("replacement")!;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Task disconnect = Task.CompletedTask;
        if (scenario == "disconnect")
            disconnect = session.DisconnectDeviceAsync(new DisconnectHost(), TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(1));
        else if (scenario == "replacement-client") session.ReplaceHandyClient(newer);
        release.TrySetResult();
        await Task.WhenAll(selected.SetupCompletion, disconnect).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(selected.Version, session.ScriptVersion);
        Assert.AreEqual("replacement", session.SelectedScriptPath);
        Assert.IsFalse(session.PlaybackReady);
        if (scenario == "replacement-client") Assert.AreSame(newer, session.Handy);
        else Assert.IsNull(session.Handy);
    }).GetAwaiter().GetResult();

    private static void Ready(HandySyncSessionController session, HandyApiClient client)
    {
        session.LoadScript("initial");
        session.ReplaceHandyClient(client);
        session.InstalledScriptClient = client;
        session.InstalledScriptVersion = session.ScriptVersion;
        session.CompleteDevicePreparation();
    }
    private static Funscript Script() { var script = new Funscript(); script.ReplaceActionsAtomically([new(0, 50)]); return script; }
    private static HandySyncSessionController Create(Func<string, Funscript>? parse = null) => new(new Host(), new(),
        () => throw new AssertFailedException("No form connection delegate expected."),
        () => throw new AssertFailedException("Script failure must use session teardown."), loadScript: parse ?? (_ => Script()));
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }
    private sealed class DisconnectHost : IHandyDisconnectHost
    {
        public void ReportDisconnectFailure(Exception error) => Assert.Fail(error.ToString());
    }
    private sealed class Host : IHandySyncSessionHost
    {
        public AppSettings Settings { get; } = new();
        public bool IsClosing => false;
        public CancellationToken LifetimeCancellation => CancellationToken.None;
        public void Post(Action callback) => throw new AssertFailedException("No form required.");
        public void Log(string message) { }
    }
}
