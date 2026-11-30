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
    }
}
