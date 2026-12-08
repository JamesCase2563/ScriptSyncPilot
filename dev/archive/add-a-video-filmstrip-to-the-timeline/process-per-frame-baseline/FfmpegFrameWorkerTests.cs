using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class FfmpegFrameWorkerTests
{
    [TestMethod]
    public void DecodedMetadata_UsesPtsAndFrameIndexInsteadOfSeekTarget()
    {
        var metadata = FfmpegFrameWorker.TryReadDecodedFrameMetadata(
            "[Parsed_showinfo_0 @ 0x1] n:   7 pts:   1234 pts_time:1.2345 pos:0");

        Assert.IsNotNull(metadata);
        Assert.AreEqual(1.2345, metadata.Value.TimestampSeconds, 0.000001);
        Assert.AreEqual(7L, metadata.Value.FrameIndex);
    }

    [TestMethod]
    public void DecodedMetadata_IgnoresInputMetadataContainingPtsTime()
    {
        var stderr = string.Join(Environment.NewLine,
            "Input #0, matroska,webm, from 'movie.mkv':",
            "  title           : pts_time:0",
            "[Parsed_showinfo_0 @ 0x1] n:   7 pts:1234 pts_time:1.2345 pos:0");

        var metadata = FfmpegFrameWorker.TryReadDecodedFrameMetadata(stderr);

        Assert.IsNotNull(metadata);
        Assert.AreEqual(1.2345, metadata.Value.TimestampSeconds, 0.000001);
        Assert.AreEqual(7L, metadata.Value.FrameIndex);
    }

    [TestMethod]
    public void DecodedMetadata_RejectsMissingOrInvalidPts()
    {
        Assert.IsNull(FfmpegFrameWorker.TryReadDecodedFrameMetadata("showinfo n: 1"));
        Assert.IsNull(FfmpegFrameWorker.TryReadDecodedFrameMetadata("showinfo pts_time:-1"));
        Assert.IsNull(FfmpegFrameWorker.TryReadDecodedFrameMetadata("showinfo pts_time:not-a-time"));
    }

    [TestMethod]
    public void Frame_RetainsDecodedTimestampSeparatelyFromRequestedSeek()
    {
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        using var frame = new FilmstripFrame(
            1.2345,
            new System.Drawing.Bitmap(130, 73),
            source,
            frameIndex: 7,
            requestedTimestampSeconds: 1.2);

        Assert.AreEqual(1.2345, frame.TimestampSeconds, 0.000001);
        Assert.AreEqual(1.2, frame.RequestedTimestampSeconds);
        Assert.AreEqual(7L, frame.FrameIndex);
    }

    [TestMethod]
    public async Task Cancellation_StopsSlowFrameRequestWithoutWaitingForDecode()
    {
        if (!FfmpegDiscovery.TryResolve("ffmpeg", out var ffmpegPath))
            Assert.Inconclusive("FFmpeg is not installed in the test environment.");

        // This deliberately slow fixture is supplied only by environments
        // that want to exercise cancellation against an active decode. A
        // missing placeholder must not start FFmpeg with an invalid path: that
        // makes the test race process startup/failure and can leave the full
        // Release test host waiting on platform-specific process cleanup.
        if (!File.Exists("slow-test-input.mkv"))
            Assert.Inconclusive("The optional slow-test-input.mkv fixture is not available.");

        var source = new FilmstripSourceIdentity("slow-test-input.mkv", 1);
        var request = new FilmstripFrameRequest(source, 0, 1, "NoSbs");
        using var cancellation = new CancellationTokenSource();
        var frameWorker = new FfmpegFrameWorker(ffmpegPath);
        var extraction = frameWorker.ExtractAsync("slow-test-input.mkv", request, cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => extraction);
    }
}
