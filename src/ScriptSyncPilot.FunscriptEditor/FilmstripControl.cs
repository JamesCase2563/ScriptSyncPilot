using System.Drawing.Drawing2D;

namespace ScriptSyncPilot.FunscriptEditor;

/// <summary>
/// Dedicated filmstrip surface below the timeline. It deliberately owns no
/// timeline input routing; keyboard focus remains with <see cref="TimelineControl"/>.
/// Frame loading and painting will be added in the following milestones.
/// </summary>
internal sealed class FilmstripControl : Control
{
    public const int DefaultHeight = 88;
    private double _viewStartSeconds;
    private double _pixelsPerSecond = 100;
    private double _durationSeconds;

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

    public void UpdateViewport(double viewStartSeconds, double pixelsPerSecond, double durationSeconds)
    {
        _viewStartSeconds = double.IsFinite(viewStartSeconds) ? viewStartSeconds : 0;
        _pixelsPerSecond = double.IsFinite(pixelsPerSecond) && pixelsPerSecond > 0 ? pixelsPerSecond : 1;
        _durationSeconds = double.IsFinite(durationSeconds) && durationSeconds >= 0 ? durationSeconds : 0;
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
            if (x >= 0 && x < bounds.Width) e.Graphics.DrawLine(marker, x, 8, x, bounds.Height - 8);
        }
    }
}
