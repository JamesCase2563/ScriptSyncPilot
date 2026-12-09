using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;

namespace ScriptSyncPilot.FunscriptEditor;

internal sealed record RangePrototypeResult(
    int RequestedFrames,
    int DecodedFrames,
    int ProcessStarts,
    double TotalMilliseconds,
    double FirstFrameMilliseconds,
    double[] TimestampErrorsMilliseconds,
    string? Failure);

internal sealed record RangeExtractionFrameResult(
    FilmstripFrameRequest Request,
    FilmstripFrame? Frame,
    string? Failure);

internal sealed record RangeExtractionResult(
    IReadOnlyList<RangeExtractionFrameResult> Frames,
    string? Failure)
{
    public IReadOnlyList<FilmstripFrame> DecodedFrames =>
        Frames.Where(result => result.Frame is not null).Select(result => result.Frame!).ToArray();
}

internal interface IRangeExtractionProcess : IDisposable
{
    Stream StandardOutput { get; }
    Task<string> StandardError { get; }
    bool HasExited { get; }
    int ExitCode { get; }
    Task WaitForExitAsync(CancellationToken cancellationToken);
    void Kill();
}

internal sealed class ProcessRangeExtractionProcess : IRangeExtractionProcess
{
    private readonly Process _process;

    private ProcessRangeExtractionProcess(Process process)
    {
        _process = process;
        StandardError = process.StandardError.ReadToEndAsync();
    }

    public Stream StandardOutput => _process.StandardOutput.BaseStream;
    public Task<string> StandardError { get; }
    public bool HasExited => _process.HasExited;
    public int ExitCode => _process.ExitCode;

    public static IRangeExtractionProcess Start(ProcessStartInfo startInfo)
    {
        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start range prototype FFmpeg process.");
        return new ProcessRangeExtractionProcess(process);
    }

    public Task WaitForExitAsync(CancellationToken cancellationToken) =>
        _process.WaitForExitAsync(cancellationToken);

    public void Kill() => _process.Kill(entireProcessTree: true);

    public void Dispose() => _process.Dispose();
}

internal static class RangeExtractionPrototype
{
    private const int Width = 130;
    private const int Height = 73;
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Editor-facing range extraction. Unlike <see cref="RunAsync"/>, this
    /// method returns owned frames with decoder metadata and per-request
    /// failures; the caller owns and must dispose returned frames.
    /// </summary>
    public static async Task<RangeExtractionResult> ExtractFramesAsync(
        string mediaPath,
        string ffmpegPath,
        IReadOnlyList<FilmstripFrameRequest> requests,
        double frameRate,
        CancellationToken cancellationToken = default,
        Func<ProcessStartInfo, IRangeExtractionProcess>? processFactory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpegPath);
        ArgumentNullException.ThrowIfNull(requests);
        ValidateSamplingDensity(requests, frameRate);
        if (requests.Count == 0) return new([], null);

        var ordered = requests.OrderBy(request => request.TimestampSeconds).ToArray();
        if (ordered.Length > FilmstripFrameRequestPlanner.MaximumFallbackRequests)
            throw new ArgumentOutOfRangeException(nameof(requests), "The range exceeds the bounded frame limit.");
        if (ordered.Select(request => request.TimestampSeconds).Distinct().Count() != ordered.Length)
            throw new ArgumentException("The range requires distinct sample timestamps.", nameof(requests));

        var start = ordered[0].TimestampSeconds;
        var duration = Math.Max(ordered[^1].TimestampSeconds - start + 1, 1);
        var info = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[]
        {
            // Keep FFmpeg timestamps in the media's absolute time domain. The
            // select expression and decoded PTS metadata must use the same
            // coordinates when the visible range starts away from zero.
            "-hide_banner", "-loglevel", "info", "-copyts", "-ss",
            start.ToString("0.######", CultureInfo.InvariantCulture), "-t",
            duration.ToString("0.######", CultureInfo.InvariantCulture), "-i", mediaPath,
            "-vf", BuildFilter(ordered, ordered[0].PresentationMode), "-frames:v", ordered.Length.ToString(CultureInfo.InvariantCulture),
            "-fps_mode", "passthrough", "-f", "image2pipe", "-vcodec", "bmp", "-pix_fmt", "bgra", "pipe:1",
        }) info.ArgumentList.Add(argument);

        using var process = (processFactory ?? ProcessRangeExtractionProcess.Start)(info);
        var stderrTask = process.StandardError;
        var bitmaps = new List<Bitmap>();
        try
        {
            while (bitmaps.Count < ordered.Length)
            {
                var bytes = await ReadBmpAsync(process.StandardOutput, cancellationToken).ConfigureAwait(false);
                if (bytes is null) break;
                using var stream = new MemoryStream(bytes);
                using var decoded = new Bitmap(stream);
                if (decoded.Width != Width || decoded.Height != Height)
                    throw new InvalidDataException("Range extraction returned an unexpected thumbnail size.");
                bitmaps.Add(new Bitmap(decoded));
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var metadata = FilmstripDecodedFrameMetadataParser.ReadAll(
                await stderrTask.ConfigureAwait(false));
            var results = new List<RangeExtractionFrameResult>(ordered.Length);
            for (var index = 0; index < ordered.Length; index++)
            {
                var request = ordered[index];
                if (index >= bitmaps.Count)
                {
                    results.Add(new(request, null, "No decoded image was returned for this request."));
                    continue;
                }
                if (index >= metadata.Length)
                {
                    bitmaps[index].Dispose();
                    results.Add(new(request, null, "No verified decoded PTS/frame identity was returned."));
                    continue;
                }
                var decoded = metadata[index];
                results.Add(new(request,
                    new FilmstripFrame(decoded.TimestampSeconds, bitmaps[index], request.Source,
                        decoded.FrameIndex, request.TimestampSeconds), null));
                bitmaps[index] = null!;
            }
            var failure = process.ExitCode == 0 ? null : "FFmpeg range process failed.";
            return new(results, failure);
        }
        catch
        {
            foreach (var bitmap in bitmaps) bitmap?.Dispose();
            try { await StopAndDrainAsync(process, stderrTask).ConfigureAwait(false); }
            catch { /* preserve the extraction failure */ }
            throw;
        }
        finally
        {
            foreach (var bitmap in bitmaps) bitmap?.Dispose();
        }
    }

    public static async Task<RangePrototypeResult> RunAsync(
        string mediaPath,
        string ffmpegPath,
        IReadOnlyList<FilmstripFrameRequest> requests,
        double frameRate,
        CancellationToken cancellationToken = default,
        Func<ProcessStartInfo, IRangeExtractionProcess>? processFactory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpegPath);
        ArgumentNullException.ThrowIfNull(requests);
        ValidateSamplingDensity(requests, frameRate);
        if (requests.Count == 0) return new(0, 0, 0, 0, double.NaN, [], null);
        var ordered = requests.OrderBy(request => request.TimestampSeconds).ToArray();
        if (ordered.Length > FilmstripFrameRequestPlanner.MaximumFallbackRequests)
            throw new ArgumentOutOfRangeException(nameof(requests), "The range exceeds the prototype frame limit.");
        if (ordered.Select(request => request.TimestampSeconds).Distinct().Count() != ordered.Length)
            throw new ArgumentException("The prototype requires distinct sample timestamps.", nameof(requests));

        var start = ordered[0].TimestampSeconds;
        var end = ordered[^1].TimestampSeconds;
        var count = ordered.Length;
        var duration = Math.Max(end - start + 1, 1);
        var filter = BuildFilter(ordered, ordered[0].PresentationMode);
        using var cache = new FilmstripFrameCache(256);
        var info = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[]
        {
            "-hide_banner", "-loglevel", "info", "-copyts", "-ss",
            start.ToString("0.######", CultureInfo.InvariantCulture), "-t",
            duration.ToString("0.######", CultureInfo.InvariantCulture), "-i", mediaPath,
            "-vf", filter, "-frames:v", count.ToString(CultureInfo.InvariantCulture),
            "-fps_mode", "passthrough", "-f", "image2pipe", "-vcodec", "bmp", "-pix_fmt", "bgra", "pipe:1",
        }) info.ArgumentList.Add(argument);

        var startedAt = Stopwatch.GetTimestamp();
        using var process = (processFactory ?? ProcessRangeExtractionProcess.Start)(info);
        var stderrTask = process.StandardError;
        var firstFrame = double.NaN;
        var decoded = 0;
        try
        {
            while (decoded < count)
            {
                var imageBytes = await ReadBmpAsync(process.StandardOutput, cancellationToken).ConfigureAwait(false);
                if (imageBytes is null) break;
                using var stream = new MemoryStream(imageBytes);
                using var image = new Bitmap(stream);
                if (image.Width != Width || image.Height != Height)
                    throw new InvalidDataException("Range prototype returned an unexpected thumbnail size.");
                var request = ordered[decoded];
                var frame = new FilmstripFrame(request.TimestampSeconds, new Bitmap(image), request.Source);
                var key = FilmstripCacheKey.Create(
                    request.Source,
                    request.TimestampSeconds,
                    request.SampleIntervalSeconds,
                    request.PresentationMode);
                try
                {
                    cache.Put(key, frame);
                }
                catch
                {
                    frame.Dispose();
                    throw;
                }
                decoded++;
                if (double.IsNaN(firstFrame)) firstFrame = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            }
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            var decodedPts = FilmstripDecodedFrameMetadataParser.ReadAll(stderr)
                .Select(record => record.TimestampSeconds)
                .ToArray();
            var errors = decodedPts.Take(Math.Min(decodedPts.Length, ordered.Length))
                .Select((pts, index) => Math.Abs(ordered[index].TimestampSeconds - pts) * 1000)
                .ToArray();
            var failures = new List<string>();
            if (process.ExitCode != 0)
                failures.Add("FFmpeg range process failed.");
            if (decoded != count)
                failures.Add($"Decoded {decoded} of {count} requested frames.");
            if (cache.Count != decoded)
                failures.Add($"Cached {cache.Count} of {decoded} decoded frames.");
            if (decodedPts.Length != decoded)
                failures.Add($"Received PTS for {decodedPts.Length} of {decoded} decoded frames.");
            return new(requests.Count, decoded, 1, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds, firstFrame, errors,
                failures.Count == 0 ? null : string.Join(" ", failures));
        }
        catch (Exception extractionException)
        {
            try
            {
                await StopAndDrainAsync(process, stderrTask).ConfigureAwait(false);
            }
            catch (Exception cleanupException)
            {
                throw new AggregateException(
                    "Range extraction failed and FFmpeg cleanup also failed.",
                    extractionException,
                    cleanupException);
            }
            throw;
        }
    }

    public static void ValidateSamplingDensity(IReadOnlyList<FilmstripFrameRequest> requests, double frameRate)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (!double.IsFinite(frameRate) || frameRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(frameRate), "A valid media frame rate is required.");

        var minimumIntervalSeconds = 1 / frameRate;
        if (requests.Any(request => request.SampleIntervalSeconds + 1e-9 < minimumIntervalSeconds))
            throw new ArgumentOutOfRangeException(
                nameof(requests),
                $"The range prototype cannot sample more densely than the media frame rate ({frameRate:0.###} fps).");
    }

    private static string BuildFilter(IReadOnlyList<FilmstripFrameRequest> requests, string presentationMode)
    {
        var thresholdExpression = "1e12";
        for (var index = requests.Count - 1; index >= 0; index--)
        {
            var timestamp = requests[index].TimestampSeconds.ToString("0.######", CultureInfo.InvariantCulture);
            thresholdExpression = $"if(eq(selected_n,{index}),{timestamp},{thresholdExpression})";
        }

        return $"select='gte(t,{thresholdExpression})',showinfo,{FilmstripPresentation.GetFilter(presentationMode)}";
    }

    private static async Task StopAndDrainAsync(IRangeExtractionProcess process, Task<string> stderrTask)
    {
        try
        {
            if (!process.HasExited) process.Kill();
        }
        catch (InvalidOperationException) when (process.HasExited) { }
        catch (Win32Exception exception)
        {
            throw new InvalidOperationException("Could not terminate the failed range process.", exception);
        }

        await process.WaitForExitAsync(CancellationToken.None).WaitAsync(CleanupTimeout).ConfigureAwait(false);
        await stderrTask.WaitAsync(CleanupTimeout).ConfigureAwait(false);
    }

    private static async Task<byte[]?> ReadBmpAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[6];
        var read = await ReadAtMostAsync(stream, header, token).ConfigureAwait(false);
        if (read == 0) return null;
        if (read != header.Length || header[0] != 'B' || header[1] != 'M')
            throw new InvalidDataException("Range prototype returned malformed BMP framing.");
        var size = BitConverter.ToInt32(header, 2);
        if (size < 54 || size > 4 * 1024 * 1024)
            throw new InvalidDataException("Range prototype returned an invalid BMP payload length.");
        var payload = new byte[size];
        Buffer.BlockCopy(header, 0, payload, 0, header.Length);
        await ReadExactlyAsync(stream, payload.AsMemory(header.Length), token).ConfigureAwait(false);
        return payload;
    }

    private static async Task<int> ReadAtMostAsync(Stream stream, byte[] buffer, CancellationToken token)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), token).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
        }
        return total;
    }

    private static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken token)
    {
        while (!buffer.IsEmpty)
        {
            var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException("Range prototype ended inside a BMP payload.");
            buffer = buffer[read..];
        }
    }
}
