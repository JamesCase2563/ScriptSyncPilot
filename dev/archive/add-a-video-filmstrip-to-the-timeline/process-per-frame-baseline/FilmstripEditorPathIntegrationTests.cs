using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
[DoNotParallelize]
public sealed class FilmstripEditorPathIntegrationTests
{
    private const int RunsPerSpan = 5;
    private static readonly FieldInfo LeasesField = typeof(FilmstripControl)
        .GetField("_leases", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo StatesField = typeof(FilmstripControl)
        .GetField("_states", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo CacheField = typeof(FilmstripFramePipeline)
        .GetField("_cache", BindingFlags.Instance | BindingFlags.NonPublic)!;

    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    public void EditorPipeline_ProducesVerifiedFramesAndBoundedLeasesForReferenceMedia()
    {
        var mediaPath = Environment.GetEnvironmentVariable("SCRIPT_SYNC_PILOT_FILMSTRIP_MEDIA");
        if (string.IsNullOrWhiteSpace(mediaPath) || !File.Exists(mediaPath))
            Assert.Inconclusive("Set SCRIPT_SYNC_PILOT_FILMSTRIP_MEDIA to run the real-media editor-path comparison.");
        if (!FfmpegDiscovery.TryResolve("ffmpeg", out var ffmpegPath))
            Assert.Inconclusive("FFmpeg is not installed in the test environment.");

        var profile = ProbeMedia(mediaPath!, ffmpegPath);
        using var form = new Form
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-2000, -2000),
            Size = new Size(800, FilmstripControl.DefaultHeight + 20),
            ShowInTaskbar = false,
        };
        using var control = new FilmstripControl { Dock = DockStyle.Fill };
        form.Controls.Add(control);
        form.Show();
        Application.DoEvents();

        using var currentProcess = Process.GetCurrentProcess();
        var workingSetBefore = currentProcess.WorkingSet64;
        foreach (var spanSeconds in new[] { 0.5, 1.0 })
        {
            var baselineRuns = new List<EditorPathRun>(RunsPerSpan);
            var candidateRuns = new List<EditorPathRun>(RunsPerSpan);

            for (var run = 0; run < RunsPerSpan; run++)
            {
                var baselineSource = new FilmstripSourceIdentity(mediaPath!, 100 + run);
                var baselineRequests = PlanRequests(baselineSource, profile.DurationSeconds, spanSeconds, run + 1);
                baselineRuns.Add(RunPerFrameBaseline(
                    control, mediaPath!, ffmpegPath, profile.FrameRate, baselineRequests,
                    profile.DurationSeconds, spanSeconds));

                var candidateSource = new FilmstripSourceIdentity(mediaPath!, 200 + run);
                var candidateRequests = PlanRequests(candidateSource, profile.DurationSeconds, spanSeconds, run + 1);
                var counters = new ProcessCounters();
                using var candidatePipeline = new FilmstripFramePipeline(
                    control,
                    rangeProcessFactory: startInfo =>
                    {
                        var process = ProcessRangeExtractionProcess.Start(startInfo);
                        counters.ProcessStarted();
                        return new CountedRangeProcess(
                            process,
                            counters);
                    });
                candidateRuns.Add(RunRangeCandidate(
                    control,
                    candidatePipeline,
                    counters,
                    mediaPath!,
                    ffmpegPath,
                    candidateRequests,
                    profile.FrameRate,
                    profile.DurationSeconds,
                    spanSeconds));
            }

            var baselineFirst = Distribution(baselineRuns.Select(run => run.FirstFrameMilliseconds));
            var baselineRange = Distribution(baselineRuns.Select(run => run.RangeMilliseconds));
            var candidateFirst = Distribution(candidateRuns.Select(run => run.FirstFrameMilliseconds));
            var candidateRange = Distribution(candidateRuns.Select(run => run.RangeMilliseconds));
            var warmRange = Distribution(candidateRuns.Select(run => run.WarmCacheMilliseconds));
            var candidatePts = candidateRuns.SelectMany(run => run.PtsErrorsMilliseconds).ToArray();
            var frameCount = candidateRuns[0].FrameCount;
            var maximumBaselineCacheBytes = baselineRuns.Max(run => run.CacheBytes);
            var maximumCacheBytes = candidateRuns.Max(run => run.CacheBytes);

            Assert.IsTrue(candidateRuns.All(run => run.FrameCount == frameCount && run.ProcessStarts == 1));
            Assert.IsTrue(baselineRuns.All(run => run.ProcessStarts == run.FrameCount));
            Assert.IsTrue(baselineRuns.All(run => run.PeakConcurrency <= 2));
            Assert.IsTrue(candidateRuns.All(run => run.PeakConcurrency == 1));
            Assert.IsTrue(candidateRuns.All(run => run.WarmAdditionalProcessStarts == 0));
            Assert.IsTrue(candidatePts.All(error => error <= 1000 / profile.FrameRate),
                "Every displayed frame must be associated with a decoded PTS within one source frame.");
            Assert.IsTrue(maximumCacheBytes <= 16 * 1024 * 1024);

            TestContext.WriteLine(
                $"{spanSeconds:0.0}s span ({frameCount} tiles): baseline first/range p50/p95 "
                + $"{baselineFirst.P50:0.0}/{baselineFirst.P95:0.0} ms, "
                + $"{baselineRange.P50:0.0}/{baselineRange.P95:0.0} ms, "
                + $"processes/range {baselineRuns[0].ProcessStarts}, peak {baselineRuns.Max(run => run.PeakConcurrency)}; "
                + $"baseline cache {baselineRuns.Max(run => run.CacheEntries)} entries/"
                + $"{maximumBaselineCacheBytes:N0} bytes; "
                + $"editor range first/range p50/p95 {candidateFirst.P50:0.0}/{candidateFirst.P95:0.0} ms, "
                + $"{candidateRange.P50:0.0}/{candidateRange.P95:0.0} ms, processes/range 1, "
                + $"peak {candidateRuns.Max(run => run.PeakConcurrency)}, PTS p95 "
                + $"{Percentile(candidatePts, 0.95):0.0} ms, cache "
                + $"{candidateRuns.Max(run => run.CacheEntries)} entries/"
                + $"{maximumCacheBytes:N0} bytes; "
                + $"warm range p50/p95 {warmRange.P50:0.0}/{warmRange.P95:0.0} ms, "
                + "additional warm-cache processes 0.");
        }

        var workingSetDelta = currentProcess.WorkingSet64 - workingSetBefore;
        TestContext.WriteLine(
            $"Reference media: {profile.Width}x{profile.Height}, {profile.FrameRate:0.###} fps, "
            + $"{profile.DurationSeconds:0.###} s; editor-process working-set delta after cold/warm runs "
            + $"{workingSetDelta / (1024d * 1024d):0.0} MiB.");
    }

    private static EditorPathRun RunPerFrameBaseline(
        FilmstripControl control,
        string mediaPath,
        string ffmpegPath,
        double frameRate,
        IReadOnlyList<FilmstripFrameRequest> requests,
        double durationSeconds,
        double spanSeconds)
    {
        using var cache = new FilmstripFrameCache(256);
        using var scheduler = new FilmstripFrameRequestScheduler(2);
        var counters = new ProcessCounters();
        var worker = new FfmpegFrameWorker(ffmpegPath);
        PrepareControl(control, requests, durationSeconds, spanSeconds);

        var watch = Stopwatch.StartNew();
        var task = scheduler.ScheduleAsync(requests, async (request, token) =>
        {
            var key = Key(request);
            var frame = await worker.ExtractAsync(
                mediaPath,
                request,
                token,
                onProcessStarted: counters.ProcessStarted,
                onMeasurement: _ => counters.ProcessExited(),
                captureDecodedTimestamp: true).ConfigureAwait(false);
            cache.Put(key, frame);
            if (cache.TryAcquire(key, out var lease) && lease is not null)
                control.PublishLease(key, lease, FilmstripFrameVisualState.Ready,
                    () => scheduler.IsCurrent(token));
        });
        var timing = PumpUntilPublished(task, control, requests.Count, watch);
        var frames = SnapshotFrames(control);
        Assert.AreEqual(requests.Count, frames.Length);
        var errors = PtsErrors(frames);
        Assert.IsTrue(errors.All(error => error <= 1000 / frameRate),
            "Every baseline frame must be associated with a decoded PTS within one source frame.");
        var cacheEntries = cache.Count;
        var cacheBytes = cache.BytesUsed;
        Assert.AreEqual(frames.Length, cacheEntries);
        Assert.IsTrue(cacheBytes <= 16 * 1024 * 1024);
        control.ResetSource(null);
        cache.Clear();
        Assert.AreEqual(0, cache.Count);
        Assert.AreEqual(0, cache.BytesUsed);
        Assert.IsTrue(frames.All(frame => frame.IsDisposed),
            "The process-per-frame baseline must release frames when its viewport is removed.");
        return new(timing.FirstFrameMilliseconds, timing.RangeMilliseconds,
            counters.ProcessStarts, counters.PeakConcurrency, errors, cacheEntries, cacheBytes,
            frames.Length, 0, 0);
    }

    private static EditorPathRun RunRangeCandidate(
        FilmstripControl control,
        FilmstripFramePipeline pipeline,
        ProcessCounters counters,
        string mediaPath,
        string ffmpegPath,
        IReadOnlyList<FilmstripFrameRequest> requests,
        double frameRate,
        double durationSeconds,
        double spanSeconds)
    {
        pipeline.ResetSource();
        PrepareControl(control, requests, durationSeconds, spanSeconds);
        var watch = Stopwatch.StartNew();
        var task = pipeline.RequestVisibleRangeAsync(mediaPath, ffmpegPath, requests);
        var timing = PumpUntilPublished(task, control, requests.Count, watch);
        var frames = SnapshotFrames(control);
        Assert.AreEqual(requests.Count, frames.Length);
        var errors = PtsErrors(frames);
        Assert.IsTrue(errors.All(error => error <= 1000 / frameRate),
            "Every integrated frame must be associated with a decoded PTS within one source frame.");
        var cache = (FilmstripFrameCache)CacheField.GetValue(pipeline)!;
        var cacheEntries = cache.Count;
        var cacheBytes = cache.BytesUsed;
        Assert.AreEqual(requests.Count, cacheEntries);
        Assert.IsTrue(cacheBytes <= 16 * 1024 * 1024);
        var firstFrameMilliseconds = timing.FirstFrameMilliseconds;
        var rangeMilliseconds = timing.RangeMilliseconds;
        var startsBeforeWarm = counters.ProcessStarts;
        var warmWatch = Stopwatch.StartNew();
        var warmTask = pipeline.RequestVisibleRangeAsync(mediaPath, ffmpegPath, requests);
        PumpUntilPublished(warmTask, control, requests.Count, warmWatch);
        var warmMilliseconds = warmWatch.Elapsed.TotalMilliseconds;
        var warmAdditionalProcessStarts = counters.ProcessStarts - startsBeforeWarm;
        pipeline.ResetSource();
        Assert.AreEqual(0, cache.Count);
        Assert.AreEqual(0, cache.BytesUsed);
        Assert.IsTrue(frames.All(frame => frame.IsDisposed),
            "Resetting the integrated source must release all frame leases and cached bitmaps.");
        return new(firstFrameMilliseconds, rangeMilliseconds, counters.ProcessStarts,
            counters.PeakConcurrency, errors, cacheEntries, cacheBytes, frames.Length, warmMilliseconds,
            warmAdditionalProcessStarts);
    }

    private static void PrepareControl(
        FilmstripControl control,
        IReadOnlyList<FilmstripFrameRequest> requests,
        double durationSeconds,
        double spanSeconds)
    {
        var start = requests[0].TimestampSeconds;
        var pixelsPerSecond = FilmstripControl.ThumbnailWidth / spanSeconds;
        control.UpdateViewport(start, pixelsPerSecond, durationSeconds);
        control.ResetSource(requests[0].Source);
        control.SetUnavailable(false);
        control.SetLoadingStates(requests.Select(Key));
    }

    private static (double FirstFrameMilliseconds, double RangeMilliseconds) PumpUntilPublished(
        Task requestTask,
        FilmstripControl control,
        int expectedFrameCount,
        Stopwatch watch)
    {
        var firstFrameMilliseconds = double.NaN;
        while (!requestTask.IsCompleted || control.TrackedFrameCount < expectedFrameCount)
        {
            Application.DoEvents();
            if (double.IsNaN(firstFrameMilliseconds) && control.TrackedFrameCount > 0)
                firstFrameMilliseconds = watch.Elapsed.TotalMilliseconds;
            if (requestTask.IsCompleted)
            {
                requestTask.GetAwaiter().GetResult();
                var states = (Dictionary<long, FilmstripFrameVisualState>)StatesField.GetValue(control)!;
                if (states.Values.Contains(FilmstripFrameVisualState.Failed))
                    throw new InvalidDataException("The editor pipeline marked one or more requested frames as failed.");
            }
            if (watch.Elapsed > TimeSpan.FromSeconds(60))
                throw new TimeoutException("The editor pipeline did not publish the complete visible range.");
            Thread.Sleep(1);
        }
        requestTask.GetAwaiter().GetResult();
        Application.DoEvents();
        return (double.IsNaN(firstFrameMilliseconds) ? watch.Elapsed.TotalMilliseconds : firstFrameMilliseconds,
            watch.Elapsed.TotalMilliseconds);
    }

    private static FilmstripFrameRequest[] PlanRequests(
        FilmstripSourceIdentity source,
        double durationSeconds,
        double spanSeconds,
        long rangeGeneration)
    {
        var pixelsPerSecond = FilmstripControl.ThumbnailWidth / spanSeconds;
        var sampleInterval = FilmstripControl.GetSampleIntervalSeconds(pixelsPerSecond);
        var start = durationSeconds / 2 - spanSeconds / 2;
        return FilmstripFrameRequestPlanner.PlanVisibleRange(
                source, start, start + spanSeconds, sampleInterval, 0, durationSeconds, "Right")
            .Select(request => request with { RangeGeneration = rangeGeneration })
            .ToArray();
    }

    private static FilmstripCacheKey Key(FilmstripFrameRequest request) =>
        FilmstripCacheKey.Create(request.Source, request.TimestampSeconds,
            request.SampleIntervalSeconds, request.PresentationMode);

    private static FilmstripFrame[] SnapshotFrames(FilmstripControl control) =>
        ((Dictionary<long, FilmstripFrameLease>)LeasesField.GetValue(control)!)
        .Values.Select(lease => lease.Frame).ToArray();

    private static double[] PtsErrors(IReadOnlyList<FilmstripFrame> frames) =>
        frames.Select(frame =>
        {
            Assert.IsNotNull(frame.RequestedTimestampSeconds);
            Assert.IsTrue(frame.FrameIndex >= 0);
            return Math.Abs(frame.TimestampSeconds - frame.RequestedTimestampSeconds!.Value) * 1000;
        }).OrderBy(error => error).ToArray();

    private static (double P50, double P95) Distribution(IEnumerable<double> values)
    {
        var ordered = values.OrderBy(value => value).ToArray();
        return (Percentile(ordered, 0.5), Percentile(ordered, 0.95));
    }

    private static double Percentile(IReadOnlyList<double> ordered, double percentile) =>
        ordered[Math.Clamp((int)Math.Ceiling(ordered.Count * percentile) - 1, 0, ordered.Count - 1)];

    private static MediaProfile ProbeMedia(string mediaPath, string ffmpegPath)
    {
        var probePath = Path.Combine(
            Path.GetDirectoryName(ffmpegPath)!,
            OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
        if (!File.Exists(probePath)) probePath = OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
        var startInfo = new ProcessStartInfo
        {
            FileName = probePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[]
        {
            "-v", "error", "-select_streams", "v:0", "-show_entries",
            "stream=width,height,avg_frame_rate:format=duration", "-of", "default=noprint_wrappers=1",
            mediaPath,
        })
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start ffprobe for the M6.5 media fixture.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidDataException($"ffprobe failed to inspect the M6.5 media fixture: {error}");

        var values = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);
        return new(
            int.Parse(values["width"], CultureInfo.InvariantCulture),
            int.Parse(values["height"], CultureInfo.InvariantCulture),
            ReadRational(values["avg_frame_rate"]),
            double.Parse(values["duration"], CultureInfo.InvariantCulture));
    }

    private static double ReadRational(string value)
    {
        var parts = value.Split('/');
        if (parts.Length != 2) throw new InvalidDataException("ffprobe returned an invalid frame rate.");
        return double.Parse(parts[0], CultureInfo.InvariantCulture)
            / double.Parse(parts[1], CultureInfo.InvariantCulture);
    }

    private sealed record MediaProfile(int Width, int Height, double FrameRate, double DurationSeconds);

    private sealed record EditorPathRun(
        double FirstFrameMilliseconds,
        double RangeMilliseconds,
        int ProcessStarts,
        int PeakConcurrency,
        double[] PtsErrorsMilliseconds,
        int CacheEntries,
        long CacheBytes,
        int FrameCount,
        double WarmCacheMilliseconds,
        int WarmAdditionalProcessStarts);

    private sealed class ProcessCounters
    {
        private int _active;
        private int _peak;
        private int _starts;

        public int ProcessStarts => Volatile.Read(ref _starts);
        public int PeakConcurrency => Volatile.Read(ref _peak);

        public void ProcessStarted()
        {
            Interlocked.Increment(ref _starts);
            var active = Interlocked.Increment(ref _active);
            int observed;
            do
            {
                observed = Volatile.Read(ref _peak);
                if (active <= observed) return;
            } while (Interlocked.CompareExchange(ref _peak, active, observed) != observed);
        }

        public void ProcessExited() => Interlocked.Decrement(ref _active);
    }

    private sealed class CountedRangeProcess : IRangeExtractionProcess
    {
        private readonly IRangeExtractionProcess _inner;
        private readonly ProcessCounters _counters;
        private int _countedExit;

        public CountedRangeProcess(IRangeExtractionProcess inner, ProcessCounters counters)
        {
            _inner = inner;
            _counters = counters;
        }

        public Stream StandardOutput => _inner.StandardOutput;
        public Task<string> StandardError => _inner.StandardError;
        public bool HasExited => _inner.HasExited;
        public int ExitCode => _inner.ExitCode;

        public async Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            await _inner.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (_inner.HasExited) CountExit();
        }

        public void Kill() => _inner.Kill();

        public void Dispose()
        {
            try { _inner.Dispose(); }
            finally { CountExit(); }
        }

        private void CountExit()
        {
            if (Interlocked.Exchange(ref _countedExit, 1) == 0)
                _counters.ProcessExited();
        }
    }
}
