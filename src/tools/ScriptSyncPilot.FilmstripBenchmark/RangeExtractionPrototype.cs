using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;
using ScriptSyncPilot.FunscriptEditor;

internal sealed record RangePrototypeResult(
    int RequestedFrames,
    int DecodedFrames,
    int ProcessStarts,
    double TotalMilliseconds,
    double FirstFrameMilliseconds,
    double[] TimestampErrorsMilliseconds,
    string? Failure);

internal static class RangeExtractionPrototype
{
    private const int Width = 130;
    private const int Height = 73;
    private static readonly Regex PtsPattern = new(@"pts_time:(?<value>-?[0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled);

    public static async Task<RangePrototypeResult> RunAsync(
        string mediaPath,
        string ffmpegPath,
        IReadOnlyList<FilmstripFrameRequest> requests,
        CancellationToken cancellationToken = default)
    {
        if (requests.Count == 0) return new(0, 0, 0, 0, double.NaN, [], null);
        var ordered = requests.OrderBy(request => request.TimestampSeconds).ToArray();
        var start = ordered[0].TimestampSeconds;
        var end = ordered[^1].TimestampSeconds;
        var interval = ordered.Length == 1 ? 1.0 / 30 : Math.Max(1.0 / 120, (end - start) / (ordered.Length - 1));
        var count = ordered.Length;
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
            "-hide_banner", "-loglevel", "info", "-ss", start.ToString("0.######", CultureInfo.InvariantCulture),
            "-i", mediaPath, "-t", Math.Max(interval * count, 0.001).ToString("0.######", CultureInfo.InvariantCulture),
            "-vf", $"fps=1/{interval.ToString("0.######", CultureInfo.InvariantCulture)},scale={Width}:{Height}:flags=bilinear,showinfo",
            "-frames:v", count.ToString(CultureInfo.InvariantCulture), "-f", "image2pipe", "-vcodec", "bmp", "-pix_fmt", "bgra", "pipe:1",
        }) info.ArgumentList.Add(argument);

        var startedAt = Stopwatch.GetTimestamp();
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start range prototype FFmpeg process.");
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var firstFrame = double.NaN;
        var decoded = 0;
        try
        {
            while (decoded < count)
            {
                var imageBytes = await ReadBmpAsync(process.StandardOutput.BaseStream, cancellationToken);
                if (imageBytes is null) break;
                using var stream = new MemoryStream(imageBytes);
                using var image = new Bitmap(stream);
                if (image.Width != Width || image.Height != Height)
                    throw new InvalidDataException("Range prototype returned an unexpected thumbnail size.");
                decoded++;
                if (double.IsNaN(firstFrame)) firstFrame = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            }
            await process.WaitForExitAsync(cancellationToken);
            var stderr = await stderrTask;
            var decodedPts = PtsPattern.Matches(stderr).Select(match =>
                double.Parse(match.Groups["value"].Value, CultureInfo.InvariantCulture)).ToArray();
            var errors = decodedPts.Take(Math.Min(decodedPts.Length, ordered.Length))
                .Select((pts, index) => Math.Abs((start + index * interval) - (start + pts)) * 1000)
                .ToArray();
            return new(requests.Count, decoded, 1, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds, firstFrame, errors,
                process.ExitCode == 0 ? null : "FFmpeg range process failed.");
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            throw;
        }
    }

    private static async Task<byte[]?> ReadBmpAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[6];
        var read = await ReadAtMostAsync(stream, header, token);
        if (read == 0) return null;
        if (read != header.Length || header[0] != 'B' || header[1] != 'M')
            throw new InvalidDataException("Range prototype returned malformed BMP framing.");
        var size = BitConverter.ToInt32(header, 2);
        if (size < 54 || size > 4 * 1024 * 1024)
            throw new InvalidDataException("Range prototype returned an invalid BMP payload length.");
        var payload = new byte[size];
        Buffer.BlockCopy(header, 0, payload, 0, header.Length);
        await ReadExactlyAsync(stream, payload.AsMemory(header.Length), token);
        return payload;
    }

    private static async Task<int> ReadAtMostAsync(Stream stream, byte[] buffer, CancellationToken token)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), token);
            if (read == 0) break;
            total += read;
        }
        return total;
    }

    private static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken token)
    {
        while (!buffer.IsEmpty)
        {
            var read = await stream.ReadAsync(buffer, token);
            if (read == 0) throw new EndOfStreamException("Range prototype ended inside a BMP payload.");
            buffer = buffer[read..];
        }
    }
}
