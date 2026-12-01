using System.Diagnostics;
namespace ScriptSyncPilot.FunscriptEditor;

internal sealed class FfmpegFrameWorker
{
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(2);
    private readonly string _executablePath;

    public FfmpegFrameWorker(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        _executablePath = executablePath;
    }

    public async Task<FilmstripFrame> ExtractAsync(
        string mediaPath,
        FilmstripFrameRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaPath);
        var startInfo = new ProcessStartInfo
        {
            FileName = _executablePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-hide_banner");
        startInfo.ArgumentList.Add("-loglevel");
        startInfo.ArgumentList.Add("error");
        startInfo.ArgumentList.Add("-ss");
        startInfo.ArgumentList.Add(request.TimestampSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add(mediaPath);
        startInfo.ArgumentList.Add("-frames:v");
        startInfo.ArgumentList.Add("1");
        startInfo.ArgumentList.Add("-vf");
        startInfo.ArgumentList.Add(FilmstripPresentation.GetFilter(request.PresentationMode));
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add("image2pipe");
        startInfo.ArgumentList.Add("-vcodec");
        startInfo.ArgumentList.Add("bmp");
        startInfo.ArgumentList.Add("-pix_fmt");
        startInfo.ArgumentList.Add("bgra");
        startInfo.ArgumentList.Add("pipe:1");

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("FFmpeg could not be started.");
        await using var output = new MemoryStream();
        var stdoutTask = process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(cancellationToken))
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryKillProcessTree(process);
            await DrainAfterCancellationAsync(stdoutTask, stderrTask, process).ConfigureAwait(false);
            throw;
        }
        if (process.ExitCode != 0 || output.Length == 0)
            throw new InvalidDataException("FFmpeg did not return a frame.");

        output.Position = 0;
        using var decoded = new Bitmap(output);
        if (decoded.Width != FilmstripPresentation.Width || decoded.Height != FilmstripPresentation.Height)
            throw new InvalidDataException("FFmpeg returned an unbounded filmstrip frame size.");
        var image = new Bitmap(decoded);
        return new FilmstripFrame(request.TimestampSeconds, image, request.Source);
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static async Task DrainAfterCancellationAsync(
        Task stdoutTask,
        Task stderrTask,
        Process process)
    {
        var cleanup = Task.WhenAll(
            IgnoreFailure(stdoutTask),
            IgnoreFailure(stderrTask),
            IgnoreFailure(process.WaitForExitAsync()));
        try { await cleanup.WaitAsync(CleanupTimeout).ConfigureAwait(false); }
        catch (TimeoutException) { }
    }

    private static async Task IgnoreFailure(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (Exception) { }
    }
}

internal static class FilmstripPresentation
{
    public const int Width = 130;
    public const int Height = 73;

    public static string GetFilter(string presentationMode) => presentationMode switch
    {
        "NoSbs" => "scale=130:73:flags=bilinear",
        "Left" => "crop=iw/2:ih:0:0,scale=130:73:flags=bilinear",
        "Right" => "crop=iw/2:ih:iw/2:0,scale=130:73:flags=bilinear",
        "Top" => "crop=iw:ih/2:0:0,scale=130:73:flags=bilinear",
        "Bottom" => "crop=iw:ih/2:0:ih/2,scale=130:73:flags=bilinear",
        _ => throw new ArgumentException("Unknown filmstrip presentation mode.", nameof(presentationMode)),
    };
}
