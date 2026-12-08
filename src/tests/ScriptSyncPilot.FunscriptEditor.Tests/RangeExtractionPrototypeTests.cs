using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
[DoNotParallelize]
public sealed class RangeExtractionPrototypeTests
{
    [TestMethod]
    public async Task Cancellation_KillsAndDisposesRangeProcess()
    {
        var process = new FakeRangeProcess(new BlockingOutputStream());
        using var cancellation = new CancellationTokenSource();

        var extraction = RangeExtractionPrototype.RunAsync(
            "fixture.mp4",
            "ffmpeg",
            CreateRequests(),
            30,
            cancellation.Token,
            _ => process);

        await process.ReadStarted.ConfigureAwait(false);
        cancellation.Cancel();

        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => extraction).ConfigureAwait(false);
        Assert.IsTrue(process.WasKilled);
        Assert.IsTrue(process.WasWaited);
        Assert.IsTrue(process.WasDisposed);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MalformedOrTruncatedBitmap_KillsAndDisposesRangeProcess(bool truncated)
    {
        var bitmap = CreateBitmapBytes();
        var malformed = truncated
            ? bitmap[..20]
            : Encoding.ASCII.GetBytes("NOTBMP");
        var process = new FakeRangeProcess(new MemoryStream(malformed));

        if (truncated)
            await Assert.ThrowsExceptionAsync<EndOfStreamException>(() => RunAsync(process)).ConfigureAwait(false);
        else
            await Assert.ThrowsExceptionAsync<InvalidDataException>(() => RunAsync(process)).ConfigureAwait(false);

        Assert.IsTrue(process.WasKilled);
        Assert.IsTrue(process.WasWaited);
        Assert.IsTrue(process.WasDisposed);
    }

    [TestMethod]
    public async Task UnexpectedDimensions_RejectsOutputAndDisposesRangeProcess()
    {
        var process = new FakeRangeProcess(new MemoryStream(CreateBitmapBytes(131, 73)));

        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => RunAsync(process)).ConfigureAwait(false);

        Assert.IsTrue(process.WasKilled);
        Assert.IsTrue(process.WasWaited);
        Assert.IsTrue(process.WasDisposed);
    }

    [TestMethod]
    public async Task ShortOutput_ReturnsFailureAndDisposesRangeProcess()
    {
        var process = new FakeRangeProcess(
            new MemoryStream(CreateBitmapBytes()),
            "[Parsed_showinfo_0 @ 0x1] n:   0 pts:   250 pts_time:0.25 pos:0");

        var result = await RunAsync(process).ConfigureAwait(false);

        Assert.AreEqual(2, result.RequestedFrames);
        Assert.AreEqual(1, result.DecodedFrames);
        StringAssert.Contains(result.Failure!, "Decoded 1 of 2 requested frames.");
        Assert.IsFalse(process.WasKilled);
        Assert.IsTrue(process.HasExited);
        Assert.IsTrue(process.WasWaited);
        Assert.IsTrue(process.WasDisposed);
    }

    [TestMethod]
    public async Task RepeatedRuns_KeepFrameAndPtsOrderStable()
    {
        var firstRun = await RunWithOrderedFramesAsync().ConfigureAwait(false);
        var secondRun = await RunWithOrderedFramesAsync().ConfigureAwait(false);

        foreach (var result in new[] { firstRun, secondRun })
        {
            Assert.AreEqual(2, result.RequestedFrames);
            Assert.AreEqual(2, result.DecodedFrames);
            Assert.IsNull(result.Failure);
            CollectionAssert.AreEqual(new[] { 0d, 0d }, result.TimestampErrorsMilliseconds);
        }
    }

    [TestMethod]
    public async Task EditorExtraction_ReturnsFramesWithVerifiedMetadataAndPerFrameFailures()
    {
        var bitmap = CreateBitmapBytes();
        var process = new FakeRangeProcess(
            new MemoryStream(bitmap.Concat(bitmap).ToArray()),
            "[Parsed_showinfo_0 @ 0x1] n: 4 pts:0 pts_time:0.25" + Environment.NewLine
            + "[Parsed_showinfo_0 @ 0x1] n: 5 pts:1 pts_time:0.75");

        var result = await RangeExtractionPrototype.ExtractFramesAsync(
            "fixture.mp4", "ffmpeg", CreateRequests(), 24, processFactory: _ => process).ConfigureAwait(false);

        Assert.IsNull(result.Failure);
        Assert.AreEqual(2, result.Frames.Count);
        Assert.IsNull(result.Frames[0].Failure);
        Assert.AreEqual(0.25, result.Frames[0].Frame!.TimestampSeconds, 0.000001);
        Assert.AreEqual(4L, result.Frames[0].Frame!.FrameIndex);
        Assert.AreEqual(0.75, result.Frames[1].Frame!.TimestampSeconds, 0.000001);
        Assert.AreEqual(5L, result.Frames[1].Frame!.FrameIndex);
        foreach (var frame in result.DecodedFrames) frame.Dispose();
    }

    [TestMethod]
    public async Task EditorExtraction_ReportsMissingMetadataPerFrame()
    {
        var bitmap = CreateBitmapBytes();
        var process = new FakeRangeProcess(
            new MemoryStream(bitmap.Concat(bitmap).ToArray()),
            "[Parsed_showinfo_0 @ 0x1] n: 4 pts:0 pts_time:0.25");

        var result = await RangeExtractionPrototype.ExtractFramesAsync(
            "fixture.mp4", "ffmpeg", CreateRequests(), 24, processFactory: _ => process).ConfigureAwait(false);

        Assert.IsNull(result.Failure);
        Assert.IsNull(result.Frames[0].Failure);
        Assert.IsNotNull(result.Frames[1].Failure);
        Assert.IsNull(result.Frames[1].Frame);
        foreach (var frame in result.DecodedFrames) frame.Dispose();
    }

    [TestMethod]
    public async Task EditorExtraction_PreservesSbsPresentationFilter()
    {
        var process = new FakeRangeProcess(
            new MemoryStream(CreateBitmapBytes()),
            "[Parsed_showinfo_0 @ 0x1] n: 4 pts:0 pts_time:0.25");
        var request = new FilmstripFrameRequest(
            new FilmstripSourceIdentity("fixture.mp4", 1), 0.25, 0.25, "Right");
        ProcessStartInfo? startInfo = null;

        var result = await RangeExtractionPrototype.ExtractFramesAsync(
            "fixture.mp4", "ffmpeg", [request], 24,
            processFactory: info => { startInfo = info; return process; }).ConfigureAwait(false);

        Assert.IsNull(result.Frames[0].Failure);
        Assert.IsTrue(
            startInfo!.ArgumentList.Any(argument =>
                argument.Contains("crop=iw/2:ih:iw/2:0,scale=130:73:flags=bilinear", StringComparison.Ordinal)),
            "The range filter must include the configured right-eye SBS crop and presentation scale.");
        foreach (var frame in result.DecodedFrames) frame.Dispose();
    }

    [TestMethod]
    public async Task SamplingDenserThanFrameRate_IsRejectedBeforeStartingProcess()
    {
        var processStarted = false;
        var source = new FilmstripSourceIdentity("fixture.mp4", 1);
        var requests = new[]
        {
            new FilmstripFrameRequest(source, 0.065, 0.065, "NoSbs"),
            new FilmstripFrameRequest(source, 0.13, 0.065, "NoSbs"),
        };

        await Assert.ThrowsExceptionAsync<ArgumentOutOfRangeException>(() =>
            RangeExtractionPrototype.RunAsync(
                "fixture.mp4",
                "ffmpeg",
                requests,
                10,
                processFactory: _ =>
                {
                    processStarted = true;
                    return new FakeRangeProcess(Stream.Null);
                })).ConfigureAwait(false);

        Assert.IsFalse(processStarted);
    }

    private static Task<RangePrototypeResult> RunAsync(FakeRangeProcess process) =>
        RangeExtractionPrototype.RunAsync(
            "fixture.mp4",
            "ffmpeg",
            CreateRequests(),
            30,
            processFactory: _ => process);

    private static async Task<RangePrototypeResult> RunWithOrderedFramesAsync()
    {
        var bitmap = CreateBitmapBytes();
        var output = bitmap.Concat(bitmap).ToArray();
        var process = new FakeRangeProcess(
            new MemoryStream(output),
            string.Join(Environment.NewLine,
                "Input #0, matroska,webm, from 'fixture.mp4':",
                "  title           : pts_time:0",
                "[Parsed_showinfo_0 @ 0x1] n:   0 pts:   250 pts_time:0.25 pos:0",
                "[Parsed_showinfo_0 @ 0x1] n:   1 pts:750 pts_time:0.75 pos:1"));
        return await RangeExtractionPrototype.RunAsync(
            "fixture.mp4",
            "ffmpeg",
            CreateRequests(reverse: true),
            30,
            processFactory: _ => process).ConfigureAwait(false);
    }

    private static IReadOnlyList<FilmstripFrameRequest> CreateRequests(bool reverse = false)
    {
        var source = new FilmstripSourceIdentity("fixture.mp4", 1);
        var requests = new[]
        {
            new FilmstripFrameRequest(source, 0.25, 0.25, "NoSbs"),
            new FilmstripFrameRequest(source, 0.75, 0.25, "NoSbs"),
        };
        return reverse ? requests.Reverse().ToArray() : requests;
    }

    private static byte[] CreateBitmapBytes(int width = 130, int height = 73)
    {
        using var bitmap = new Bitmap(width, height);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Bmp);
        return stream.ToArray();
    }

    private sealed class FakeRangeProcess(
        Stream standardOutput,
        string standardError = "",
        int exitCode = 0) : IRangeExtractionProcess
    {
        public Stream StandardOutput { get; } = standardOutput;
        public Task<string> StandardError { get; } = Task.FromResult(standardError);
        public bool HasExited { get; private set; }
        public int ExitCode { get; } = exitCode;
        public bool WasKilled { get; private set; }
        public bool WasWaited { get; private set; }
        public bool WasDisposed { get; private set; }
        public Task ReadStarted => StandardOutput is BlockingOutputStream blocking
            ? blocking.ReadStarted.Task
            : Task.CompletedTask;

        public Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            WasWaited = true;
            HasExited = true;
            return Task.CompletedTask;
        }

        public void Kill()
        {
            WasKilled = true;
            HasExited = true;
        }

        public void Dispose()
        {
            WasDisposed = true;
            StandardOutput.Dispose();
        }
    }

    private sealed class BlockingOutputStream : Stream
    {
        public TaskCompletionSource ReadStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
