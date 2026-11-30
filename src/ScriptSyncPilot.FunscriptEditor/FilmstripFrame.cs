using System.Drawing;

namespace ScriptSyncPilot.FunscriptEditor;

/// <summary>Identifies the media/lifecycle source that produced a filmstrip frame.</summary>
internal sealed record FilmstripSourceIdentity(string MediaPath, long Generation);

/// <summary>
/// A decoded filmstrip frame with the exact media timestamp used for selection.
/// The bitmap is owned by this instance and must be disposed when the frame leaves
/// the cache or is rejected as stale.
/// </summary>
internal sealed class FilmstripFrame : IDisposable
{
    public FilmstripFrame(
        double timestampSeconds,
        Bitmap image,
        FilmstripSourceIdentity source)
    {
        if (!double.IsFinite(timestampSeconds) || timestampSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(timestampSeconds));
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(source);

        TimestampSeconds = timestampSeconds;
        Image = image;
        Width = image.Width;
        Height = image.Height;
        Source = source;
    }

    public double TimestampSeconds { get; }
    public Bitmap Image { get; }
    public int Width { get; }
    public int Height { get; }
    public FilmstripSourceIdentity Source { get; }

    public void Dispose() => Image.Dispose();
}
