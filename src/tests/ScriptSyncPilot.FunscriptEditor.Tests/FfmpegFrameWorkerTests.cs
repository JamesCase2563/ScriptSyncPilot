using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class FfmpegFrameWorkerTests
{
    [TestMethod]
    public async Task Cancellation_StopsSlowFrameRequestWithoutWaitingForDecode()
    {
        if (!FfmpegDiscovery.TryResolve("ffmpeg", out var ffmpegPath))
            Assert.Inconclusive("FFmpeg is not installed in the test environment.");

        var source = new FilmstripSourceIdentity("slow-test-input.mkv", 1);
        var request = new FilmstripFrameRequest(source, 0, 1, "NoSbs");
        using var cancellation = new CancellationTokenSource();
        var frameWorker = new FfmpegFrameWorker(ffmpegPath);
        var extraction = frameWorker.ExtractAsync("slow-test-input.mkv", request, cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => extraction);
    }
}
