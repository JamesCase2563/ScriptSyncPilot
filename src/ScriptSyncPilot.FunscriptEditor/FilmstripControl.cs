using System.Drawing.Drawing2D;

namespace ScriptSyncPilot.FunscriptEditor;

internal enum FilmstripFrameVisualState
{
    Loading,
    Unavailable,
    Failed,
    Ready,
}

/// <summary>
/// Dedicated filmstrip surface below the timeline. It deliberately owns no
/// timeline input routing; keyboard focus remains with <see cref="TimelineControl"/>.
/// Frame loading and painting will be added in the following milestones.
/// </summary>
internal sealed class FilmstripControl : Control
{
    public const int DefaultHeight = 88;
    private const int MaximumTrackedFrameStates = 1024;
    private double _viewStartSeconds;
    private double _pixelsPerSecond = 100;
    private double _durationSeconds;
    private readonly Dictionary<long, FilmstripFrameVisualState> _states = new();
    private bool _unavailable;

    public FilmstripControl()
    {
        Dock = DockStyle.Bottom;
        Height = DefaultHeight;
        MinimumSize = new Size(0, DefaultHeight);
        TabStop = false;
        AccessibleName = "Video filmstrip";
        AccessibleDescription = "Video thumbnail row below the timeline.";
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    internal double ViewStartSeconds => _viewStartSeconds;
    internal double PixelsPerSecond => _pixelsPerSecond;
    internal double DurationSeconds => _durationSeconds;
    internal int TrackedStateCount => _states.Count;

    public void UpdateViewport(double viewStartSeconds, double pixelsPerSecond, double durationSeconds)
    {
        _viewStartSeconds = double.IsFinite(viewStartSeconds) ? viewStartSeconds : 0;
        _pixelsPerSecond = double.IsFinite(pixelsPerSecond) && pixelsPerSecond > 0 ? pixelsPerSecond : 1;
        _durationSeconds = double.IsFinite(durationSeconds) && durationSeconds >= 0 ? durationSeconds : 0;
        Invalidate();
    }

    public void SetUnavailable(bool unavailable)
    {
        _unavailable = unavailable;
        Invalidate();
    }

    public void SetFrameState(double timestampSeconds, FilmstripFrameVisualState state)
    {
        if (!double.IsFinite(timestampSeconds) || timestampSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(timestampSeconds));
        var timestamp = (long)Math.Round(timestampSeconds * 1000);
        _states[timestamp] = state;
        if (_states.Count > MaximumTrackedFrameStates)
        {
            // Keep the states nearest the current viewport. This avoids
            // retaining one entry per frame for long media while preserving
            // useful feedback during rapid scrolling.
            var center = _viewStartSeconds + ClientSize.Width / _pixelsPerSecond / 2;
            var evict = _states.Keys
                .OrderByDescending(key => Math.Abs(key / 1000.0 - center))
                .First();
            _states.Remove(evict);
        }
        Invalidate();
    }

    public void ClearFrameStates()
    {
        _states.Clear();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var bounds = ClientRectangle;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        e.Graphics.SmoothingMode = SmoothingMode.None;
        using var background = new SolidBrush(Color.FromArgb(24, 24, 24));
        e.Graphics.FillRectangle(background, bounds);
        using var separator = new Pen(Color.FromArgb(65, 65, 65));
        e.Graphics.DrawLine(separator, 0, 0, bounds.Right, 0);

        // Keep the same time-to-client transform as TimelineControl. Actual
        // frame painting will consume this transform in the next milestone.
        using var marker = new Pen(Color.FromArgb(45, 45, 45));
        var firstSecond = Math.Max(0, (int)Math.Floor(_viewStartSeconds));
        var lastSecond = Math.Min(_durationSeconds, _viewStartSeconds + bounds.Width / _pixelsPerSecond);
        for (var second = firstSecond; second <= lastSecond; second++)
        {
            var x = (int)Math.Round((second - _viewStartSeconds) * _pixelsPerSecond);
            if (x < 0 || x >= bounds.Width) continue;
            var state = _unavailable
                ? FilmstripFrameVisualState.Unavailable
                : _states.GetValueOrDefault(second * 1000, FilmstripFrameVisualState.Loading);
            var tile = new Rectangle(x + 2, 8, Math.Max(1, (int)Math.Round(_pixelsPerSecond) - 4), bounds.Height - 16);
            using var fill = new SolidBrush(GetStateColor(state));
            e.Graphics.FillRectangle(fill, tile);
            e.Graphics.DrawLine(marker, x, 8, x, bounds.Height - 8);
            using var textBrush = new SolidBrush(Color.FromArgb(190, 190, 190));
            TextRenderer.DrawText(e.Graphics, GetStateText(state), Font, tile, Color.FromArgb(190, 190, 190),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    private static Color GetStateColor(FilmstripFrameVisualState state) => state switch
    {
        FilmstripFrameVisualState.Unavailable => Color.FromArgb(52, 52, 52),
        FilmstripFrameVisualState.Failed => Color.FromArgb(78, 45, 45),
        FilmstripFrameVisualState.Ready => Color.FromArgb(48, 65, 48),
        _ => Color.FromArgb(45, 45, 45),
    };

    private static string GetStateText(FilmstripFrameVisualState state) => state switch
    {
        FilmstripFrameVisualState.Unavailable => "Unavailable",
        FilmstripFrameVisualState.Failed => "Failed",
        FilmstripFrameVisualState.Ready => "Frame",
        _ => "Loading…",
    };
}
