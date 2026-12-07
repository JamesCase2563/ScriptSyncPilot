using System.Drawing;

namespace ScriptSyncPilot.FunscriptEditor;

/// <summary>Identifies the media/lifecycle source that produced a filmstrip frame.</summary>
internal sealed record FilmstripSourceIdentity(string MediaPath, long Generation);

/// <summary>
/// A decoded filmstrip frame. TimestampSeconds is decoder-reported media time;
/// it is deliberately not the requested seek timestamp.
/// The bitmap is owned by this instance and must be disposed when the frame leaves
/// the cache or is rejected as stale.
/// </summary>
internal sealed class FilmstripFrame : IDisposable
{
    private bool _disposed;
    public FilmstripFrame(
        double timestampSeconds,
        Bitmap image,
        FilmstripSourceIdentity source,
        long frameIndex = -1,
        double? requestedTimestampSeconds = null)
    {
        if (!double.IsFinite(timestampSeconds) || timestampSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(timestampSeconds));
        if (frameIndex < -1)
            throw new ArgumentOutOfRangeException(nameof(frameIndex));
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(source);

        TimestampSeconds = timestampSeconds;
        RequestedTimestampSeconds = requestedTimestampSeconds;
        FrameIndex = frameIndex;
        Image = image;
        Width = image.Width;
        Height = image.Height;
        Source = source;
    }

    public double TimestampSeconds { get; }
    public double? RequestedTimestampSeconds { get; }
    public long FrameIndex { get; }
    public Bitmap Image { get; }
    public int Width { get; }
    public int Height { get; }
    public FilmstripSourceIdentity Source { get; }

    internal bool IsDisposed => _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Image.Dispose();
    }
}
