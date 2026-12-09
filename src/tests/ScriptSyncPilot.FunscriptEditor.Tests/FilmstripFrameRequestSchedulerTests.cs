using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
[DoNotParallelize]
public sealed class FilmstripFrameRequestSchedulerTests
{
    [TestMethod]
    public void Planner_ReturnsVisibleRangeWithPrefetchAndClampsToDuration()
    {
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var requests = FilmstripFrameRequestPlanner.PlanVisibleRange(source, 10, 20, 5, 5, 22, "NoSbs");

        CollectionAssert.AreEqual(new[] { 5.0, 10.0, 15.0, 20.0 }, requests.Select(request => request.TimestampSeconds).ToArray());
        Assert.IsTrue(requests.All(request => ReferenceEquals(request.Source, source)));
    }

    [TestMethod]
    public void Planner_CapsLongVisibleRanges()
    {
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var requests = FilmstripFrameRequestPlanner.PlanVisibleRange(
            source, 0, 10_000, 1, 10, 10_000, "NoSbs");

        Assert.AreEqual(FilmstripFrameRequestPlanner.MaximumFallbackRequests, requests.Count);
    }

    [TestMethod]
    public async Task Scheduler_CancelsPreviousBatch()
    {
        using var scheduler = new FilmstripFrameRequestScheduler(1);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var first = scheduler.ScheduleAsync(
            [new(source, 0, 1, "NoSbs")],
            async (_, token) =>
            {
                started.SetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { cancelled.SetResult(); throw; }
            });
        await started.Task.ConfigureAwait(false);
        var second = scheduler.ScheduleAsync([], static (_, _) => Task.CompletedTask);
        await cancelled.Task.ConfigureAwait(false);
        await second.ConfigureAwait(false);
        try
        {
            await first.ConfigureAwait(false);
            Assert.Fail("The superseded request batch should be cancelled.");
        }
        catch (OperationCanceledException)
        {
        }
    }

    [TestMethod]
    public async Task Scheduler_RetainsInflightRequestsSharedByUpdatedRanges()
    {
        using var scheduler = new FilmstripFrameRequestScheduler(1);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRequest = new FilmstripFrameRequest(source, 0, 1, "NoSbs", 1);
        var obsoleteRequest = new FilmstripFrameRequest(source, 1, 1, "NoSbs", 1);
        var replacementRequest = new FilmstripFrameRequest(source, 2, 1, "NoSbs", 2);
        var retainedRuns = 0;
        var obsoleteRuns = 0;
        var replacementRuns = 0;
        var active = 0;
        var maximumActive = 0;

        var firstBatch = scheduler.ScheduleAsync([firstRequest, obsoleteRequest], async (request, _) =>
        {
            var currentActive = Interlocked.Increment(ref active);
            InterlockedMax(ref maximumActive, currentActive);
            try
            {
                if (request.TimestampSeconds == firstRequest.TimestampSeconds)
                {
                    Interlocked.Increment(ref retainedRuns);
                    firstStarted.SetResult();
                    await releaseFirst.Task.ConfigureAwait(false);
                }
                else
                {
                    Interlocked.Increment(ref obsoleteRuns);
                }
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });
        await firstStarted.Task.ConfigureAwait(false);

        var nextBatch = scheduler.ScheduleAsync(
            [firstRequest with { RangeGeneration = 2 }, replacementRequest],
            (request, _) =>
            {
                var currentActive = Interlocked.Increment(ref active);
                InterlockedMax(ref maximumActive, currentActive);
                try
                {
                    if (request.TimestampSeconds == replacementRequest.TimestampSeconds)
                        Interlocked.Increment(ref replacementRuns);
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
                return Task.CompletedTask;
            });

        releaseFirst.SetResult();
        await nextBatch.ConfigureAwait(false);
        try
        {
            await firstBatch.ConfigureAwait(false);
            Assert.Fail("The batch containing an obsolete queued request should be cancelled.");
        }
        catch (OperationCanceledException)
        {
        }

        Assert.AreEqual(1, retainedRuns);
        Assert.AreEqual(0, obsoleteRuns);
        Assert.AreEqual(1, replacementRuns);
        Assert.AreEqual(1, maximumActive);
    }

    [TestMethod]
    public async Task Scheduler_DisposeCancelsActiveExtraction()
    {
        var scheduler = new FilmstripFrameRequestScheduler(1);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var extraction = scheduler.ScheduleAsync(
            [new(source, 0, 1, "NoSbs")],
            async (_, token) =>
            {
                started.SetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    cancelled.SetResult();
                    throw;
                }
            });

        await started.Task.ConfigureAwait(false);
        scheduler.Dispose();
        await cancelled.Task.ConfigureAwait(false);

        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => extraction).ConfigureAwait(false);
        scheduler.Dispose();
    }

    [TestMethod]
    public async Task Scheduler_DoesNotPublishStaleResultAfterReplacement()
    {
        using var scheduler = new FilmstripFrameRequestScheduler(1);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted = 0;

        var first = scheduler.ScheduleAsync(
            [new FilmstripFrameRequest(source, 0, 1, "NoSbs", 1)],
            async (_, token) =>
            {
                started.SetResult();
                await release.Task.ConfigureAwait(false);
                if (scheduler.IsCurrent(token)) Interlocked.Increment(ref accepted);
            });
        await started.Task.ConfigureAwait(false);

        await scheduler.ScheduleAsync([], static (_, _) => Task.CompletedTask).ConfigureAwait(false);
        release.SetResult();
        await first.ConfigureAwait(false);

        Assert.AreEqual(0, accepted);
    }

    [TestMethod]
    public async Task Scheduler_PropagatesWorkerFailureAndCanBeReused()
    {
        using var scheduler = new FilmstripFrameRequestScheduler(1);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            scheduler.ScheduleAsync(
                [new FilmstripFrameRequest(source, 0, 1, "NoSbs")],
                static (_, _) => Task.FromException(new InvalidOperationException("decode failed"))))
            .ConfigureAwait(false);

        await scheduler.ScheduleAsync([], static (_, _) => Task.CompletedTask).ConfigureAwait(false);
    }

    [STATestMethod]
    public void Pipeline_ResetSourceIsIdempotentAndClearsControl()
    {
        using var control = new FilmstripControl();
        using var pipeline = new FilmstripFramePipeline(control);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);

        pipeline.ResetSource(source);
        pipeline.ResetSource(source);

        Assert.AreEqual(0, control.TrackedStateCount);
    }

    [STATestMethod]
    public void Pipeline_RestoresCachedFramesForUnchangedRequestsAfterViewportClearsLeases()
    {
        using var control = new FilmstripControl();
        using var pipeline = new FilmstripFramePipeline(control);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var request = new FilmstripFrameRequest(source, 1.3, 1.3, "NoSbs");
        var key = FilmstripCacheKey.Create(
            source, request.TimestampSeconds, request.SampleIntervalSeconds, request.PresentationMode);
        var cache = (FilmstripFrameCache)typeof(FilmstripFramePipeline)
            .GetField("_cache", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(pipeline)!;
        cache.Put(key, CreateFrame(source, request.TimestampSeconds, 7));

        pipeline.RequestVisibleRangeAsync("movie.mkv", "ffmpeg", [request]).GetAwaiter().GetResult();
        Assert.AreEqual(1, control.TrackedFrameCount);

        control.UpdateViewport(0, 50, 10);
        Assert.AreEqual(0, control.TrackedFrameCount);
        control.UpdateViewport(0, 100, 10);

        pipeline.RequestVisibleRangeAsync("movie.mkv", "ffmpeg", [request]).GetAwaiter().GetResult();

        Assert.AreEqual(1, control.TrackedFrameCount);
    }

    [STATestMethod]
    public void Pipeline_PublishesRangeFramesAndOwnsThemThroughCacheAndLease()
    {
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var requests = new[]
        {
            new FilmstripFrameRequest(source, 1.3, 1.3, "NoSbs", 4),
            new FilmstripFrameRequest(source, 2.6, 1.3, "NoSbs", 4),
        };
        var bmp = CreateBitmapBytes();
        var process = new PipelineFakeProcess(
            new MemoryStream(bmp.Concat(bmp).ToArray()),
            "[Parsed_showinfo_0 @ 0x1] n: 10 pts:0 pts_time:1.3" + Environment.NewLine
            + "[Parsed_showinfo_0 @ 0x1] n: 11 pts:1 pts_time:2.6");
        using var control = new FilmstripControl();
        using var pipeline = new FilmstripFramePipeline(control, rangeProcessFactory: _ => process);

        pipeline.RequestVisibleRangeAsync("movie.mkv", "ffmpeg", requests).GetAwaiter().GetResult();

        Assert.AreEqual(2, control.TrackedFrameCount);
        var cache = (FilmstripFrameCache)typeof(FilmstripFramePipeline)
            .GetField("_cache", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(pipeline)!;
        Assert.AreEqual(2, cache.Count);
        Assert.IsTrue(cache.BytesUsed > 0);
    }

    [STATestMethod]
    public void Pipeline_RetriesMissingFramesForUnchangedRequests()
    {
        using var control = new FilmstripControl();
        using var pipeline = new FilmstripFramePipeline(control);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var request = new FilmstripFrameRequest(source, 1.3, 1.3, "NoSbs");
        var key = FilmstripCacheKey.Create(
            source, request.TimestampSeconds, request.SampleIntervalSeconds, request.PresentationMode);
        var states = (Dictionary<long, FilmstripFrameVisualState>)typeof(FilmstripControl)
            .GetField("_states", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(control)!;
        var missingExecutable = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "ffmpeg.exe");

        pipeline.RequestVisibleRangeAsync("movie.mkv", missingExecutable, [request]).GetAwaiter().GetResult();
        Assert.AreEqual(FilmstripFrameVisualState.Failed, states[key.TimestampMilliseconds]);

        pipeline.RequestVisibleRangeAsync("movie.mkv", missingExecutable, [request]).GetAwaiter().GetResult();

        Assert.AreEqual(FilmstripFrameVisualState.Failed, states[key.TimestampMilliseconds]);
    }

    [STATestMethod]
    public void Pipeline_ReturnsFailureForPublishedFailedThumbnail()
    {
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var request = new FilmstripFrameRequest(source, 1.3, 1.3, "NoSbs", 4);
        var process = new PipelineFakeProcess(new MemoryStream(), string.Empty);
        using var control = new FilmstripControl();
        using var pipeline = new FilmstripFramePipeline(control, rangeProcessFactory: _ => process);
        var states = (Dictionary<long, FilmstripFrameVisualState>)typeof(FilmstripControl)
            .GetField("_states", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(control)!;

        var outcome = pipeline.RequestVisibleRangeAsync("movie.mkv", "ffmpeg", [request])
            .GetAwaiter().GetResult();

        Assert.IsFalse(outcome.Succeeded);
        CollectionAssert.Contains(outcome.Failures.ToArray(), "No decoded image was returned for this request.");
        Assert.AreEqual(
            FilmstripFrameVisualState.Failed,
            states[FilmstripCacheKey.Create(source, request.TimestampSeconds,
                request.SampleIntervalSeconds, request.PresentationMode).TimestampMilliseconds]);
    }

    [TestMethod]
    public void Scheduler_RespectsConcurrencyLimit()
    {
        Task.Run(Scheduler_RespectsConcurrencyLimitAsync).GetAwaiter().GetResult();
    }

    private static async Task Scheduler_RespectsConcurrencyLimitAsync()
    {
        using var scheduler = new FilmstripFrameRequestScheduler(2);
        var active = 0;
        var maximum = 0;
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var requests = Enumerable.Range(0, 8)
            .Select(index => new FilmstripFrameRequest(source, index, 1, "NoSbs"))
            .ToArray();

        scheduler.ScheduleAsync(requests, (_, token) => Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var current = Interlocked.Increment(ref active);
            InterlockedMax(ref maximum, current);
            try
            {
                Thread.Sleep(5);
                token.ThrowIfCancellationRequested();
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        }, token)).GetAwaiter().GetResult();

        Assert.IsTrue(maximum <= 2, $"Maximum concurrency was {maximum}.");
    }

    [TestMethod]
    public async Task Scheduler_CoalescesEquivalentRequests()
    {
        using var scheduler = new FilmstripFrameRequestScheduler(2);
        var source = new FilmstripSourceIdentity("movie.mkv", 7);
        var request = new FilmstripFrameRequest(source, 1.25, 0.5, "NoSbs", 3);
        var count = 0;

        await scheduler.ScheduleAsync([request, request, request], (_, _) =>
        {
            Interlocked.Increment(ref count);
            return Task.CompletedTask;
        }).ConfigureAwait(false);

        Assert.AreEqual(1, count);
    }

    [TestMethod]
    public async Task Scheduler_CoalescesAcrossRangeGenerationsAndBoundsQueue()
    {
        using var scheduler = new FilmstripFrameRequestScheduler(2);
        var source = new FilmstripSourceIdentity("movie.mkv", 7);
        var requests = Enumerable.Range(0, FilmstripFrameRequestScheduler.MaximumQueuedRequests + 20)
            .Select(index => new FilmstripFrameRequest(
                source, index, 0.5, "NoSbs", index + 1L))
            .Concat([
                new FilmstripFrameRequest(source, 0, 0.5, "NoSbs", 999),
                new FilmstripFrameRequest(source, 1, 0.5, "NoSbs", 1000)])
            .ToArray();
        var count = 0;

        await scheduler.ScheduleAsync(requests, (_, _) =>
        {
            Interlocked.Increment(ref count);
            return Task.CompletedTask;
        }).ConfigureAwait(false);

        Assert.AreEqual(FilmstripFrameRequestScheduler.MaximumQueuedRequests, count);
    }

    [TestMethod]
    public void FrameRange_RejectsUnboundedOrReversedRequests()
    {
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        Assert.ThrowsException<ArgumentOutOfRangeException>(() =>
            FilmstripFrameRangeRequest.Create(source, 2, 1, 10, "NoSbs"));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() =>
            FilmstripFrameRangeRequest.Create(source, 0, 1, 0, "NoSbs"));
    }

    [TestMethod]
    public void FrameSequence_PreservesExactTimestampAndFrameOrder()
    {
        var source = new FilmstripSourceIdentity("movie.mkv", 2);
        var request = FilmstripFrameRangeRequest.Create(source, 1, 2, 3, "NoSbs");
        using var first = CreateFrame(source, 1.001, 30);
        using var second = CreateFrame(source, 1.034, 31);

        var frames = FilmstripFrameSequence.Validate(request, [first, second]);

        Assert.AreEqual(1.001, frames[0].TimestampSeconds, 0.000001);
        Assert.AreEqual(30L, frames[0].FrameIndex);
        Assert.AreEqual(31L, frames[1].FrameIndex);
    }

    [TestMethod]
    public void FrameSequence_RejectsOutOfOrderOrOutOfRangeMetadata()
    {
        var source = new FilmstripSourceIdentity("movie.mkv", 2);
        var request = FilmstripFrameRangeRequest.Create(source, 1, 2, 3, "NoSbs");
        using var first = CreateFrame(source, 1.5, 20);
        using var second = CreateFrame(source, 1.4, 19);

        Assert.ThrowsException<InvalidDataException>(() =>
            FilmstripFrameSequence.Validate(request, [first, second]));
    }

    private static FilmstripFrame CreateFrame(FilmstripSourceIdentity source, double timestamp, long index) =>
        new(timestamp, new Bitmap(4, 2), source, index);

    private static byte[] CreateBitmapBytes()
    {
        using var bitmap = new Bitmap(130, 73);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Bmp);
        return stream.ToArray();
    }

    private sealed class PipelineFakeProcess(Stream output, string standardError) : IRangeExtractionProcess
    {
        public Stream StandardOutput { get; } = output;
        public Task<string> StandardError { get; } = Task.FromResult(standardError);
        public bool HasExited { get; private set; }
        public int ExitCode => 0;
        public void Kill() => HasExited = true;
        public Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            HasExited = true;
            return Task.CompletedTask;
        }
        public void Dispose() => StandardOutput.Dispose();
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int observed;
        do
        {
            observed = Volatile.Read(ref target);
            if (value <= observed) return;
        } while (Interlocked.CompareExchange(ref target, value, observed) != observed);
    }
}
