using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ScriptSyncPilot.FunscriptEditor;

internal static class Program
{
    private const int DefaultRuns = 3;
    private const double BenchmarkTrackWidth = 1000;
    private const int MaximumRequests = 64;
    private const int MaximumConcurrency = 2;
    private const int RangeChangeDelayMilliseconds = 75;

    private static async Task<int> Main(string[] args)
    {
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase)
            || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine("Usage: ScriptSyncPilot.FilmstripBenchmark --media <path> [--ffmpeg <path>] [--ffprobe <path>] [--runs <count>] [--output <report.md>]");
            return 0;
        }

        try
        {
            var options = BenchmarkOptions.Parse(args);
            var profile = await ProbeMediaAsync(options);
            var result = await RunBenchmarkAsync(options, profile);
            if (options.OutputPath is not null)
            {
                var outputPath = Path.GetFullPath(options.OutputPath);
                var outputDirectory = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(outputDirectory))
                    Directory.CreateDirectory(outputDirectory);
                await File.WriteAllTextAsync(outputPath, result.Report, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }

            Console.WriteLine(result.Report);
            return result.HasFailures ? 2 : 0;
        }
        catch (Exception exception) when (exception is ArgumentException
            or IOException
            or InvalidOperationException
            or JsonException
            or System.ComponentModel.Win32Exception
            or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Benchmark failed ({exception.GetType().Name}): {exception.Message}");
            return 1;
        }
    }

    private static async Task<MediaProfile> ProbeMediaAsync(BenchmarkOptions options)
    {
        if (!File.Exists(options.MediaPath))
            throw new FileNotFoundException("Benchmark media was not found.");

        var file = new FileInfo(options.MediaPath);
        var probePath = options.FfprobePath ?? ResolveFfprobePath(options.FfmpegPath);
        var probeResult = await RunProcessAsync(probePath,
        [
            "-v", "error",
            "-show_entries", "format=duration:stream=codec_name,width,height,avg_frame_rate,r_frame_rate",
            "-select_streams", "v:0",
            "-of", "json",
            options.MediaPath,
        ]);
        if (probeResult.ExitCode != 0)
            throw new InvalidDataException("ffprobe could not inspect the benchmark media.");

        using var document = JsonDocument.Parse(probeResult.StandardOutput);
        var root = document.RootElement;
        if (!root.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array
            || !root.TryGetProperty("format", out var format))
            throw new InvalidDataException("ffprobe returned incomplete media information.");
        var stream = streams.EnumerateArray().FirstOrDefault();
        if (stream.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The benchmark media has no video stream.");
        var duration = ReadJsonNumber(format, "duration");
        var frameRate = ReadJsonRational(stream, "avg_frame_rate");
        if (frameRate <= 0)
            frameRate = ReadJsonRational(stream, "r_frame_rate");
        if (!double.IsFinite(duration) || duration < 1)
            throw new InvalidDataException("The benchmark media must be at least one second long.");

        var version = await RunProcessAsync(options.FfmpegPath, ["-version"]);
        if (version.ExitCode != 0)
            throw new InvalidOperationException("FFmpeg version query failed.");
        var versionLine = version.StandardOutput.Split(
            ['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "unknown";

        return new MediaProfile(
            Path.GetExtension(options.MediaPath).ToLowerInvariant(),
            file.Length,
            duration,
            stream.TryGetProperty("codec_name", out var codec) ? codec.GetString() ?? "unknown" : "unknown",
            stream.TryGetProperty("width", out var width) ? width.GetInt32() : 0,
            stream.TryGetProperty("height", out var height) ? height.GetInt32() : 0,
            frameRate,
            versionLine);
    }

    private static string ResolveFfprobePath(string ffmpegPath)
    {
        if (Path.IsPathFullyQualified(ffmpegPath) && File.Exists(ffmpegPath))
        {
            var directory = Path.GetDirectoryName(ffmpegPath)!;
            var executableName = OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
            var sibling = Path.Combine(directory, executableName);
            if (File.Exists(sibling)) return sibling;
        }
        return OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
    }

    private static double ReadJsonNumber(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property))
            return double.NaN;
        var text = property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : property.ToString();
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : double.NaN;
    }

    private static double ReadJsonRational(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property)
            || property.ValueKind != JsonValueKind.String)
            return 0;
        var parts = property.GetString()?.Split('/');
        if (parts is not { Length: 2 }
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator)
            || denominator == 0)
            return 0;
        return numerator / denominator;
    }

    private static async Task<ProcessResult> RunProcessAsync(string executable, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("A benchmark helper process could not be started.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var stdout = await stdoutTask;
        _ = await stderrTask;
        return new ProcessResult(process.ExitCode, stdout);
    }

    private static async Task<BenchmarkOutput> RunBenchmarkAsync(BenchmarkOptions options, MediaProfile profile)
    {
        var report = new StringBuilder();
        var allResults = new List<BatchResult>();
        var prototypeScenarios = new List<RangePrototypeScenario>();
        report.AppendLine("# Filmstrip Extraction Baseline and Range Prototype");
        report.AppendLine();
        report.AppendLine($"- **Date (UTC):** {DateTimeOffset.UtcNow:O}");
        report.AppendLine($"- **OS:** {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
        report.AppendLine($"- **Runtime:** .NET {Environment.Version}; {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; {Environment.ProcessorCount} logical processors");
        report.AppendLine($"- **FFmpeg:** {profile.FfmpegVersion}");
        report.AppendLine($"- **Media:** {profile.Extension}, {profile.FileBytes / (1024d * 1024d):0.0} MiB, {profile.DurationSeconds:0.###} s, {profile.Codec}, {profile.Width}x{profile.Height}, {FormatFrameRate(profile.FrameRate)} fps");
        report.AppendLine($"- **Configuration:** {options.Runs} cold runs per span; cache capacity 256; max concurrency {MaximumConcurrency}; FFmpeg PTS capture enabled");
        report.AppendLine();
        report.AppendLine("Media path and file name are intentionally omitted. First-frame timing ends when the decoded frame is cached; WinForms paint/display time is not measured.");
        report.AppendLine();

        var scenarios = new[] { 0.5, 1.0 }
            .Select(span =>
            {
                var source = new FilmstripSourceIdentity("benchmark-source", 1);
                var requests = PlanRequests(source, profile.DurationSeconds, span, 0, 1);
                RangeExtractionPrototype.ValidateSamplingDensity(requests, profile.FrameRate);
                return (Span: span, Requests: requests);
            })
            .ToArray();

        foreach (var (span, requests) in scenarios)
        {
            using var cache = new FilmstripFrameCache(256);
            using var scheduler = new FilmstripFrameRequestScheduler(MaximumConcurrency);
            var coldResults = new List<BatchResult>(options.Runs);

            for (var run = 0; run < options.Runs; run++)
            {
                cache.Clear();
                coldResults.Add(await RunBatchAsync(
                    options.MediaPath,
                    options.FfmpegPath,
                    requests,
                    cache,
                    scheduler));
            }
            allResults.AddRange(coldResults);

            var warmResult = await RunBatchAsync(
                options.MediaPath,
                options.FfmpegPath,
                requests,
                cache,
                scheduler);
            allResults.Add(warmResult);
            AppendScenarioReport(report, span, requests.Count, coldResults, warmResult);
            var prototypeRuns = new List<RangePrototypeResult>(options.Runs);
            for (var run = 0; run < options.Runs; run++)
                prototypeRuns.Add(await RangeExtractionPrototype.RunAsync(
                    options.MediaPath,
                    options.FfmpegPath,
                    requests,
                    profile.FrameRate));
            var prototypeScenario = new RangePrototypeScenario(span, requests.Count, coldResults, prototypeRuns);
            prototypeScenarios.Add(prototypeScenario);
            AppendRangePrototypeReport(report, prototypeScenario);
        }

        var stressScenario = await RunRangeChangeStressAsync(options, profile);
        allResults.AddRange(stressScenario.BatchResults);
        AppendRangeChangeReport(report, stressScenario.BatchResults, stressScenario.MaxConcurrentProcesses);
        var timestampToleranceMilliseconds = Math.Max(0.5, 500 / profile.FrameRate);
        var baselineTimestampViolations = CountTimestampErrorsOutsideTolerance(
            allResults.SelectMany(result => result.PtsErrorMilliseconds),
            timestampToleranceMilliseconds);
        var prototypeTimestampViolations = CountTimestampErrorsOutsideTolerance(
            prototypeScenarios.SelectMany(scenario => scenario.PrototypeRuns)
                .SelectMany(result => result.TimestampErrorsMilliseconds),
            timestampToleranceMilliseconds);
        var hasPrototypeFailures = prototypeScenarios.SelectMany(scenario => scenario.PrototypeRuns)
            .Any(result => result.Failure is not null);
        report.AppendLine($"Timestamp accuracy tolerance: {timestampToleranceMilliseconds:0.###} ms (half a source frame). Baseline violations: {baselineTimestampViolations}; prototype violations: {prototypeTimestampViolations}.");
        return new BenchmarkOutput(
            report.ToString(),
            hasPrototypeFailures
                || allResults.Any(result => result.Failures > 0)
                || baselineTimestampViolations > 0
                || prototypeTimestampViolations > 0
                || stressScenario.MaxConcurrentProcesses > MaximumConcurrency);
    }

    private static void AppendRangePrototypeReport(StringBuilder report, RangePrototypeScenario scenario)
    {
        report.AppendLine($"## One-process visible-range prototype — {scenario.SpanSeconds:0.0}-second viewport");
        report.AppendLine();
        report.AppendLine("This benchmark-only prototype decodes all requested samples from one bounded FFmpeg range process; it does not alter the editor implementation.");
        var runs = scenario.PrototypeRuns;
        report.AppendLine($"- **Runs:** {runs.Count}; frames per run: {scenario.RequestedFrames}; requested/decoded frames: {runs.Sum(result => result.RequestedFrames)}/{runs.Sum(result => result.DecodedFrames)}; FFmpeg process starts: {runs.Sum(result => result.ProcessStarts)}");
        AppendDistribution(report, "Baseline cold range completion", scenario.BaselineRuns.Select(result => result.TotalMilliseconds));
        AppendDistribution(report, "Prototype time to first frame-ready thumbnail", runs.Select(result => result.FirstFrameMilliseconds));
        AppendDistribution(report, "Prototype range completion", runs.Select(result => result.TotalMilliseconds));
        AppendDistribution(report, "Prototype decoded PTS error", runs.SelectMany(result => result.TimestampErrorsMilliseconds));
        var failures = runs.Where(result => result.Failure is not null).Select(result => result.Failure!).ToArray();
        report.AppendLine($"- **Prototype failures:** {failures.Length}");
        if (failures.Length > 0) report.AppendLine($"- **Failure details:** {string.Join(", ", failures.Distinct(StringComparer.Ordinal))}");
        report.AppendLine();
    }

    private static IReadOnlyList<FilmstripFrameRequest> PlanRequests(
        FilmstripSourceIdentity source,
        double durationSeconds,
        double requestedSpanSeconds,
        double centerOffsetSeconds,
        long generation)
    {
        var spanSeconds = Math.Min(requestedSpanSeconds, durationSeconds);
        var center = durationSeconds / 2 + centerOffsetSeconds;
        center = Math.Clamp(center, spanSeconds / 2, durationSeconds - spanSeconds / 2);
        var start = center - spanSeconds / 2;
        var end = start + spanSeconds;
        var pixelsPerSecond = BenchmarkTrackWidth / spanSeconds;
        var sampleInterval = FilmstripControl.GetSampleIntervalSeconds(pixelsPerSecond);
        return FilmstripFrameRequestPlanner.PlanVisibleRange(
                source,
                start,
                end,
                sampleInterval,
                0,
                durationSeconds,
                "NoSbs",
                MaximumRequests)
            .Select(request => request with { RangeGeneration = generation })
            .ToArray();
    }

    private static async Task<BatchResult> RunBatchAsync(
        string mediaPath,
        string ffmpegPath,
        IReadOnlyList<FilmstripFrameRequest> requests,
        FilmstripFrameCache cache,
        FilmstripFrameRequestScheduler scheduler,
        SharedProcessConcurrencyTracker? sharedProcessConcurrency = null)
    {
        var metrics = new BatchMetrics(requests.Count, sharedProcessConcurrency);
        var batchStart = Stopwatch.GetTimestamp();
        var worker = new FfmpegFrameWorker(ffmpegPath);
        var scheduleTask = scheduler.ScheduleAsync(requests, async (request, cancellationToken) =>
        {
            if (!scheduler.IsCurrent(cancellationToken))
                return;
            metrics.RecordQueueWait(ElapsedMilliseconds(batchStart));
            var key = FilmstripCacheKey.Create(
                request.Source,
                request.TimestampSeconds,
                request.SampleIntervalSeconds,
                request.PresentationMode);

            if (cache.TryAcquire(key, out var cachedLease) && cachedLease is not null)
            {
                cachedLease.Dispose();
                if (scheduler.IsCurrent(cancellationToken))
                    metrics.RecordReady(cacheHit: true);
                return;
            }

            var processStarted = 0;
            try
            {
                var frame = await worker.ExtractAsync(
                    mediaPath,
                    request,
                    cancellationToken,
                    onProcessStarted: () =>
                    {
                        processStarted = 1;
                        metrics.RecordProcessStarted();
                    },
                    onMeasurement: measurement => metrics.RecordExtraction(request.TimestampSeconds, measurement),
                    captureDecodedTimestamp: true).ConfigureAwait(false);

                if (!scheduler.IsCurrent(cancellationToken))
                {
                    frame.Dispose();
                    metrics.RecordStaleDiscard();
                    return;
                }

                try
                {
                    cache.Put(key, frame);
                }
                catch
                {
                    frame.Dispose();
                    throw;
                }
                metrics.RecordReady(cacheHit: false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                metrics.RecordCancelledRequest();
            }
            catch (Exception exception)
            {
                metrics.RecordFailure(exception.GetType().Name);
            }
            finally
            {
                if (processStarted != 0)
                    metrics.RecordProcessFinished();
            }
        });

        try
        {
            await scheduleTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            metrics.RecordBatchCancellation();
        }
        return metrics.CreateResult(ElapsedMilliseconds(batchStart));
    }

    private static async Task<RangeChangeStressResult> RunRangeChangeStressCoreAsync(
        BenchmarkOptions options,
        MediaProfile profile)
    {
        var source = new FilmstripSourceIdentity("benchmark-source", 2);
        using var cache = new FilmstripFrameCache(256);
        using var scheduler = new FilmstripFrameRequestScheduler(MaximumConcurrency);
        var processConcurrency = new SharedProcessConcurrencyTracker();
        var results = new List<BatchResult>(3);
        var pendingBatches = new List<Task<BatchResult>>(3);
        var spans = new[] { 0.5, 1.0, 0.5 };
        var offsets = new[] { 0.0, 0.5, 1.0 };

        for (var index = 0; index < spans.Length; index++)
        {
            var requests = PlanRequests(source, profile.DurationSeconds, spans[index], offsets[index], index + 1);
            var batchTask = RunBatchAsync(
                options.MediaPath,
                options.FfmpegPath,
                requests,
                cache,
                scheduler,
                processConcurrency);
            pendingBatches.Add(batchTask);
            if (index < spans.Length - 1)
                await Task.Delay(RangeChangeDelayMilliseconds);
        }

        foreach (var pendingBatch in pendingBatches)
            results.Add(await pendingBatch.ConfigureAwait(false));
        return new(results, processConcurrency.MaxConcurrentProcesses);
    }

    private static void AppendScenarioReport(
        StringBuilder report,
        double spanSeconds,
        int requestedFrames,
        IReadOnlyList<BatchResult> coldRuns,
        BatchResult warmRun)
    {
        report.AppendLine($"## {spanSeconds:0.0}-second viewport");
        report.AppendLine();
        report.AppendLine($"- **Requested frames per range:** {requestedFrames}");
        report.AppendLine($"- **Cold runs:** {coldRuns.Count}; frames ready: {coldRuns.Sum(run => run.FramesReady)}/{coldRuns.Sum(run => run.RequestedFrames)}; FFmpeg process starts: {coldRuns.Sum(run => run.ProcessStarts)}; max concurrent processes: {coldRuns.Max(run => run.MaxConcurrentProcesses)}");
        AppendDistribution(report, "Cold time to first frame-ready thumbnail", coldRuns.Select(run => run.FirstFrameMilliseconds));
        AppendDistribution(report, "Cold time to complete range", coldRuns.Select(run => run.TotalMilliseconds));
        AppendDistribution(report, "Queue wait per request", coldRuns.SelectMany(run => run.QueueWaitMilliseconds));
        AppendDistribution(report, "FFmpeg process-start call", coldRuns.SelectMany(run => run.ProcessStartMilliseconds));
        AppendDistribution(report, "FFmpeg process run", coldRuns.SelectMany(run => run.ProcessRunMilliseconds));
        AppendDistribution(report, "Bitmap decode/copy", coldRuns.SelectMany(run => run.BitmapDecodeMilliseconds));
        AppendDistribution(report, "Decoded PTS error", coldRuns.SelectMany(run => run.PtsErrorMilliseconds));
        AppendByteDistribution(report, "FFmpeg image output", coldRuns.SelectMany(run => run.OutputBytes));
        report.AppendLine($"- **PTS samples unavailable:** {coldRuns.Sum(run => run.PtsSamplesUnavailable)}");
        report.AppendLine($"- **Cold failures / stale discards:** {coldRuns.Sum(run => run.Failures)} / {coldRuns.Sum(run => run.StaleDiscards)}");
        AppendFailureTypes(report, coldRuns);
        report.AppendLine($"- **Warm cache:** {warmRun.TotalMilliseconds:0.0} ms total; {warmRun.CacheHits}/{warmRun.RequestedFrames} cache hits; {warmRun.ProcessStarts} FFmpeg process starts");
        if (warmRun.Failures > 0)
            AppendFailureTypes(report, [warmRun]);
        report.AppendLine();
    }

    private static Task<RangeChangeStressResult> RunRangeChangeStressAsync(
        BenchmarkOptions options,
        MediaProfile profile) =>
        RunRangeChangeStressCoreAsync(options, profile);

    private static void AppendByteDistribution(StringBuilder report, string name, IEnumerable<long> values)
    {
        var samples = values.Order().ToArray();
        if (samples.Length == 0)
        {
            report.AppendLine($"- **{name}:** unavailable");
            return;
        }
        report.AppendLine($"- **{name}:** p50 {Percentile(samples, 0.50) / 1024d:0.0} KiB; p95 {Percentile(samples, 0.95) / 1024d:0.0} KiB; n={samples.Length}");
    }

    private static void AppendRangeChangeReport(
        StringBuilder report,
        IReadOnlyList<BatchResult> results,
        int maxConcurrentProcesses)
    {
        report.AppendLine("## Rapid range-change scenario");
        report.AppendLine();
        report.AppendLine($"Three ranges were scheduled with {RangeChangeDelayMilliseconds} ms between them (0.5 s, 1 s, 0.5 s). Superseded batches: {results.Count(result => result.BatchCancelled || result.CancelledRequests > 0)}; cancelled requests: {results.Sum(result => result.CancelledRequests)}; process starts: {results.Sum(result => result.ProcessStarts)}; scenario-wide max concurrent processes: {maxConcurrentProcesses} (configured limit: {MaximumConcurrency}); stale frames discarded: {results.Sum(result => result.StaleDiscards)}.");
        var finalRange = results[^1];
        report.AppendLine($"Final range: {finalRange.FramesReady}/{finalRange.RequestedFrames} frames ready in {finalRange.TotalMilliseconds:0.0} ms; {finalRange.Failures} failures.");
        AppendFailureTypes(report, results);
        report.AppendLine();
    }

    private static void AppendFailureTypes(StringBuilder report, IEnumerable<BatchResult> results)
    {
        var counts = results
            .SelectMany(result => result.FailureTypes)
            .GroupBy(failure => failure.Key, StringComparer.Ordinal)
            .Select(group => $"{group.Key}={group.Sum(failure => failure.Value)}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (counts.Length > 0)
            report.AppendLine($"- **Failure types:** {string.Join(", ", counts)}");
    }

    private static void AppendDistribution(StringBuilder report, string name, IEnumerable<double> values)
    {
        var samples = values.Where(double.IsFinite).Order().ToArray();
        if (samples.Length == 0)
        {
            report.AppendLine($"- **{name}:** unavailable");
            return;
        }
        report.AppendLine($"- **{name}:** p50 {Percentile(samples, 0.50):0.0} ms; p95 {Percentile(samples, 0.95):0.0} ms; n={samples.Length}");
    }

    private static double Percentile(IReadOnlyList<double> sortedValues, double percentile)
    {
        var index = Math.Clamp((int)Math.Ceiling(percentile * sortedValues.Count) - 1, 0, sortedValues.Count - 1);
        return sortedValues[index];
    }

    private static long Percentile(IReadOnlyList<long> sortedValues, double percentile)
    {
        var index = Math.Clamp((int)Math.Ceiling(percentile * sortedValues.Count) - 1, 0, sortedValues.Count - 1);
        return sortedValues[index];
    }

    private static string FormatFrameRate(double frameRate) =>
        frameRate > 0 ? frameRate.ToString("0.###", CultureInfo.InvariantCulture) : "unknown";

    private static int CountTimestampErrorsOutsideTolerance(IEnumerable<double> errors, double toleranceMilliseconds) =>
        errors.Count(error => !double.IsFinite(error) || error > toleranceMilliseconds);

    private static double ElapsedMilliseconds(long startTimestamp) =>
        Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;

    private sealed record BenchmarkOptions(
        string MediaPath,
        string FfmpegPath,
        string? FfprobePath,
        string? OutputPath,
        int Runs)
    {
        public static BenchmarkOptions Parse(string[] args)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < args.Length; index++)
            {
                var option = args[index];
                if (!option.StartsWith("--", StringComparison.Ordinal) || index + 1 >= args.Length)
                    throw new ArgumentException("Options require a value.");
                if (option is not ("--media" or "--ffmpeg" or "--ffprobe" or "--runs" or "--output"))
                    throw new ArgumentException("Unknown option.");
                values[option] = args[++index];
            }

            if (!values.TryGetValue("--media", out var mediaPath) || string.IsNullOrWhiteSpace(mediaPath))
                throw new ArgumentException("--media is required.");
            var ffmpegPath = values.GetValueOrDefault("--ffmpeg", "ffmpeg");
            var ffprobePath = values.GetValueOrDefault("--ffprobe");
            var outputPath = values.GetValueOrDefault("--output");
            var runs = DefaultRuns;
            if (values.TryGetValue("--runs", out var runText)
                && (!int.TryParse(runText, NumberStyles.None, CultureInfo.InvariantCulture, out runs)
                    || runs is < 1 or > 20))
                throw new ArgumentException("--runs must be between 1 and 20.");
            return new BenchmarkOptions(mediaPath, ffmpegPath, ffprobePath, outputPath, runs);
        }
    }

    private sealed record ProcessResult(int ExitCode, string StandardOutput);

    private sealed record BenchmarkOutput(string Report, bool HasFailures);

    private sealed record RangeChangeStressResult(
        IReadOnlyList<BatchResult> BatchResults,
        int MaxConcurrentProcesses);

    private sealed record MediaProfile(
        string Extension,
        long FileBytes,
        double DurationSeconds,
        string Codec,
        int Width,
        int Height,
        double FrameRate,
        string FfmpegVersion);

    private sealed record BatchResult(
        int RequestedFrames,
        int FramesReady,
        int CacheHits,
        int Failures,
        int ProcessStarts,
        int MaxConcurrentProcesses,
        int StaleDiscards,
        int CancelledRequests,
        bool BatchCancelled,
        int PtsSamplesUnavailable,
        IReadOnlyDictionary<string, int> FailureTypes,
        double TotalMilliseconds,
        double FirstFrameMilliseconds,
        double[] QueueWaitMilliseconds,
        double[] ProcessStartMilliseconds,
        double[] ProcessRunMilliseconds,
        double[] BitmapDecodeMilliseconds,
        long[] OutputBytes,
        double[] PtsErrorMilliseconds);

    private sealed record RangePrototypeScenario(
        double SpanSeconds,
        int RequestedFrames,
        IReadOnlyList<BatchResult> BaselineRuns,
        IReadOnlyList<RangePrototypeResult> PrototypeRuns);

    private sealed class BatchMetrics(
        int requestedFrames,
        SharedProcessConcurrencyTracker? sharedProcessConcurrency = null)
    {
        private readonly long _startedAt = Stopwatch.GetTimestamp();
        private readonly ConcurrentBag<double> _queueWait = [];
        private readonly ConcurrentBag<double> _processStart = [];
        private readonly ConcurrentBag<double> _processRun = [];
        private readonly ConcurrentBag<double> _bitmapDecode = [];
        private readonly ConcurrentBag<double> _ptsError = [];
        private readonly ConcurrentBag<long> _outputBytes = [];
        private readonly ConcurrentDictionary<string, int> _failureTypes = new(StringComparer.Ordinal);
        private int _framesReady;
        private int _cacheHits;
        private int _failures;
        private int _processStarts;
        private int _activeProcesses;
        private int _maxConcurrentProcesses;
        private int _staleDiscards;
        private int _cancelledRequests;
        private int _batchCancelled;
        private int _ptsSamplesUnavailable;
        private long _firstFrameTimestamp;

        public void RecordQueueWait(double milliseconds) => _queueWait.Add(milliseconds);

        public void RecordProcessStarted()
        {
            Interlocked.Increment(ref _processStarts);
            sharedProcessConcurrency?.RecordStarted();
            var active = Interlocked.Increment(ref _activeProcesses);
            var currentMax = Volatile.Read(ref _maxConcurrentProcesses);
            while (active > currentMax)
            {
                var previous = Interlocked.CompareExchange(ref _maxConcurrentProcesses, active, currentMax);
                if (previous == currentMax) break;
                currentMax = previous;
            }
        }

        public void RecordProcessFinished()
        {
            Interlocked.Decrement(ref _activeProcesses);
            sharedProcessConcurrency?.RecordFinished();
        }

        public void RecordExtraction(double requestedTimestampSeconds, FilmstripFrameExtractionMeasurement measurement)
        {
            _processStart.Add(measurement.ProcessStartMilliseconds);
            _processRun.Add(measurement.ProcessRunMilliseconds);
            _bitmapDecode.Add(measurement.BitmapDecodeMilliseconds);
            _outputBytes.Add(measurement.OutputBytes);
            if (measurement.DecodedTimestampSeconds is { } decodedTimestamp)
                _ptsError.Add(Math.Abs(decodedTimestamp - requestedTimestampSeconds) * 1000);
            else
                Interlocked.Increment(ref _ptsSamplesUnavailable);
        }

        public void RecordReady(bool cacheHit)
        {
            if (cacheHit) Interlocked.Increment(ref _cacheHits);
            Interlocked.Increment(ref _framesReady);
            Interlocked.CompareExchange(ref _firstFrameTimestamp, Stopwatch.GetTimestamp(), 0);
        }

        public void RecordFailure(string failureType)
        {
            Interlocked.Increment(ref _failures);
            _failureTypes.AddOrUpdate(failureType, 1, static (_, count) => count + 1);
        }

        public void RecordStaleDiscard() => Interlocked.Increment(ref _staleDiscards);
        public void RecordCancelledRequest() => Interlocked.Increment(ref _cancelledRequests);
        public void RecordBatchCancellation() => Interlocked.Exchange(ref _batchCancelled, 1);

        public BatchResult CreateResult(double totalMilliseconds)
        {
            var firstFrame = Volatile.Read(ref _firstFrameTimestamp);
            return new BatchResult(
                requestedFrames,
                Volatile.Read(ref _framesReady),
                Volatile.Read(ref _cacheHits),
                Volatile.Read(ref _failures),
                Volatile.Read(ref _processStarts),
                Volatile.Read(ref _maxConcurrentProcesses),
                Volatile.Read(ref _staleDiscards),
                Volatile.Read(ref _cancelledRequests),
                Volatile.Read(ref _batchCancelled) != 0,
                Volatile.Read(ref _ptsSamplesUnavailable),
                new Dictionary<string, int>(_failureTypes),
                totalMilliseconds,
                firstFrame == 0 ? double.NaN : Stopwatch.GetElapsedTime(_startedAt, firstFrame).TotalMilliseconds,
                _queueWait.ToArray(),
                _processStart.ToArray(),
                _processRun.ToArray(),
                _bitmapDecode.ToArray(),
                _outputBytes.ToArray(),
                _ptsError.ToArray());
        }
    }

    private sealed class SharedProcessConcurrencyTracker
    {
        private int _activeProcesses;
        private int _maxConcurrentProcesses;

        public int MaxConcurrentProcesses => Volatile.Read(ref _maxConcurrentProcesses);

        public void RecordStarted()
        {
            var active = Interlocked.Increment(ref _activeProcesses);
            var currentMax = Volatile.Read(ref _maxConcurrentProcesses);
            while (active > currentMax)
            {
                var previous = Interlocked.CompareExchange(ref _maxConcurrentProcesses, active, currentMax);
                if (previous == currentMax) break;
                currentMax = previous;
            }
        }

        public void RecordFinished() => Interlocked.Decrement(ref _activeProcesses);
    }
}
