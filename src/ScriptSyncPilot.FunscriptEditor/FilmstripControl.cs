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
    public const int ThumbnailWidth = FilmstripPresentation.Width;
    public const int ThumbnailHeight = FilmstripPresentation.Height;
    private const int MaximumTrackedFrameStates = 1024;
    private double _viewStartSeconds;
    private double _pixelsPerSecond = 100;
    private double _durationSeconds;
    private readonly Dictionary<long, FilmstripFrameVisualState> _states = new();
    private readonly Queue<long> _stateOrder = new();
    private readonly Dictionary<long, FilmstripFrame> _frames = new();
    private readonly Dictionary<long, FilmstripFrameLease> _leases = new();
    private bool _unavailable;
    private FilmstripSourceIdentity? _source;
    private long? _selectedTimestampMilliseconds;

    public event Action<double>? FrameSelected;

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
    internal double? SelectedTimestampSeconds => _selectedTimestampMilliseconds / 1000.0;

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

    public void ResetSource(FilmstripSourceIdentity? source)
    {
        _source = source;
        ClearFrameStates();
    }

    public void SetFrameState(double timestampSeconds, FilmstripFrameVisualState state)
    {
        if (!double.IsFinite(timestampSeconds) || timestampSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(timestampSeconds));
        var timestamp = (long)Math.Round(timestampSeconds * 1000);
        var isNew = !_states.ContainsKey(timestamp);
        _states[timestamp] = state;
        if (isNew) _stateOrder.Enqueue(timestamp);
        while (_states.Count > MaximumTrackedFrameStates && _stateOrder.Count > 0)
        {
            _states.Remove(_stateOrder.Dequeue());
        }
        Invalidate();
    }

    public void SetLoadingStates(IEnumerable<double> timestamps)
    {
        ArgumentNullException.ThrowIfNull(timestamps);
        foreach (var timestamp in timestamps.Take(FilmstripFrameRequestPlanner.MaximumFallbackRequests))
            SetFrameState(timestamp, FilmstripFrameVisualState.Loading);
    }

    public void ClearFrameStates()
    {
        _states.Clear();
        _stateOrder.Clear();
        _frames.Clear();
        foreach (var lease in _leases.Values) lease.Dispose();
        _leases.Clear();
        _selectedTimestampMilliseconds = null;
        Invalidate();
    }

    public void SetFrame(FilmstripCacheKey key, FilmstripFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        _frames[key.TimestampMilliseconds] = frame;
        Invalidate();
    }

    public void SetFrameLease(FilmstripCacheKey key, FilmstripFrameLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (_leases.Remove(key.TimestampMilliseconds, out var previous)) previous.Dispose();
        _leases[key.TimestampMilliseconds] = lease;
        _frames[key.TimestampMilliseconds] = lease.Frame;
        Invalidate();
    }

    public void PublishFrame(FilmstripCacheKey key, FilmstripFrame frame, FilmstripFrameVisualState state)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => PublishFrame(key, frame, state))); }
            catch (InvalidOperationException) { }
            return;
        }
        SetFrame(key, frame);
        SetFrameState(key.TimestampMilliseconds / 1000.0, state);
    }

    public void PublishLease(FilmstripCacheKey key, FilmstripFrameLease lease, FilmstripFrameVisualState state)
    {
        if (IsDisposed) { lease.Dispose(); return; }
        if (_source is not null && key.Source != _source) { lease.Dispose(); return; }
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => PublishLease(key, lease, state))); }
            catch (InvalidOperationException) { lease.Dispose(); }
            return;
        }
        SetFrameLease(key, lease);
        SetFrameState(key.TimestampMilliseconds / 1000.0, state);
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
            var centerX = (int)Math.Round((second - _viewStartSeconds) * _pixelsPerSecond);
            if (centerX + ThumbnailWidth / 2 < 0 || centerX - ThumbnailWidth / 2 >= bounds.Width) continue;
            var state = _unavailable
                ? FilmstripFrameVisualState.Unavailable
                : _states.GetValueOrDefault(second * 1000, FilmstripFrameVisualState.Loading);
            var tile = new Rectangle(
                centerX - ThumbnailWidth / 2,
                Math.Max(0, (bounds.Height - ThumbnailHeight) / 2),
                ThumbnailWidth,
                ThumbnailHeight);
            if (_frames.TryGetValue(second * 1000, out var frame) && !frame.IsDisposed)
            {
                e.Graphics.DrawImage(frame.Image, tile);
                if (_selectedTimestampMilliseconds == second * 1000)
                {
                    using var selectedPen = new Pen(SystemColors.Highlight, 2);
                    e.Graphics.DrawRectangle(selectedPen, tile);
                    TextRenderer.DrawText(e.Graphics, $"{frame.TimestampSeconds:0.###} s", Font,
                        new Rectangle(tile.X, tile.Bottom - 18, tile.Width, 18),
                        Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
                }
                continue;
            }
            using var fill = new SolidBrush(GetStateColor(state));
            e.Graphics.FillRectangle(fill, tile);
            e.Graphics.DrawLine(marker, centerX, tile.Top, centerX, tile.Bottom);
            if (_selectedTimestampMilliseconds == second * 1000)
            {
                using var selectedPen = new Pen(SystemColors.Highlight, 2);
                e.Graphics.DrawRectangle(selectedPen, tile);
            }
            using var textBrush = new SolidBrush(Color.FromArgb(190, 190, 190));
            TextRenderer.DrawText(e.Graphics, GetStateText(state), Font, tile, Color.FromArgb(190, 190, 190),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var lease in _leases.Values) lease.Dispose();
            _leases.Clear();
            _frames.Clear();
        }
        base.Dispose(disposing);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _frames.Count == 0) return;

        var seconds = _viewStartSeconds + e.X / _pixelsPerSecond;
        var selected = _frames.Values
            .OrderBy(frame => Math.Abs(frame.TimestampSeconds - seconds))
            .FirstOrDefault();
        if (selected is null) return;

        _selectedTimestampMilliseconds = (long)Math.Round(selected.TimestampSeconds * 1000);
        Invalidate();
        FrameSelected?.Invoke(selected.TimestampSeconds);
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
