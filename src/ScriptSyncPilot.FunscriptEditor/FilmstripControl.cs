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
    private long _sampleIntervalMilliseconds = 1300;
    private double _durationSeconds;
    private readonly Dictionary<long, FilmstripFrameVisualState> _states = new();
    private readonly Queue<long> _stateOrder = new();
    private readonly Dictionary<long, FilmstripFrameLease> _leases = new();
    private readonly Queue<long> _leaseOrder = new();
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
    internal int TrackedFrameCount => _leases.Count;
    internal double? SelectedTimestampSeconds => _selectedTimestampMilliseconds / 1000.0;

    public void UpdateViewport(double viewStartSeconds, double pixelsPerSecond, double durationSeconds)
    {
        var previousSampleIntervalMilliseconds = _sampleIntervalMilliseconds;
        _viewStartSeconds = double.IsFinite(viewStartSeconds) ? viewStartSeconds : 0;
        _pixelsPerSecond = double.IsFinite(pixelsPerSecond) && pixelsPerSecond > 0 ? pixelsPerSecond : 1;
        _durationSeconds = double.IsFinite(durationSeconds) && durationSeconds >= 0 ? durationSeconds : 0;
        _sampleIntervalMilliseconds = GetSampleIntervalMilliseconds(_pixelsPerSecond);
        if (_sampleIntervalMilliseconds > previousSampleIntervalMilliseconds)
            ClearFrameStates();
        Invalidate();
    }

    internal static double GetSampleIntervalSeconds(double pixelsPerSecond) =>
        GetSampleIntervalMilliseconds(pixelsPerSecond) / 1000.0;

    private static long GetSampleIntervalMilliseconds(double pixelsPerSecond)
    {
        var scale = double.IsFinite(pixelsPerSecond) && pixelsPerSecond > 0 ? pixelsPerSecond : 1;
        return Math.Max(17, (long)Math.Ceiling(ThumbnailWidth * 1000.0 / scale));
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

    public void SetLoadingStates(IEnumerable<FilmstripCacheKey> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var requestedKeys = keys.Take(FilmstripFrameRequestPlanner.MaximumFallbackRequests).ToArray();
        var requestedTimestamps = requestedKeys
            .Select(key => key.TimestampMilliseconds)
            .ToHashSet();

        foreach (var timestamp in _leases.Keys.Where(timestamp => !requestedTimestamps.Contains(timestamp)).ToArray())
        {
            if (_leases.Remove(timestamp, out var lease))
                lease.Dispose();
        }
        _leaseOrder.Clear();
        foreach (var timestamp in _leases.Keys)
            _leaseOrder.Enqueue(timestamp);

        _states.Clear();
        _stateOrder.Clear();

        foreach (var key in requestedKeys)
        {
            var timestamp = key.TimestampMilliseconds;
            var state = _leases.ContainsKey(timestamp)
                ? FilmstripFrameVisualState.Ready
                : FilmstripFrameVisualState.Loading;
            SetFrameState(timestamp / 1000.0, state);
        }
    }

    public void ClearFrameStates()
    {
        _states.Clear();
        _stateOrder.Clear();
        foreach (var lease in _leases.Values) lease.Dispose();
        _leases.Clear();
        _leaseOrder.Clear();
        _selectedTimestampMilliseconds = null;
        Invalidate();
    }

    public void SetFrameLease(FilmstripCacheKey key, FilmstripFrameLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (_source is not null && key.Source != _source) { lease.Dispose(); return; }
        if (key.SampleIntervalMilliseconds != _sampleIntervalMilliseconds) { lease.Dispose(); return; }
        if (_leases.Remove(key.TimestampMilliseconds, out var previous)) previous.Dispose();
        _leases[key.TimestampMilliseconds] = lease;
        _leaseOrder.Enqueue(key.TimestampMilliseconds);
        while (_leases.Count > MaximumTrackedFrameStates && _leaseOrder.Count > 0)
        {
            var timestamp = _leaseOrder.Dequeue();
            if (_leases.Remove(timestamp, out var evicted)) evicted.Dispose();
        }
        Invalidate();
    }

    public void PublishLease(
        FilmstripCacheKey key,
        FilmstripFrameLease lease,
        FilmstripFrameVisualState state,
        Func<bool>? isCurrent = null)
    {
        if (isCurrent is not null && !isCurrent()) { lease.Dispose(); return; }
        if (IsDisposed) { lease.Dispose(); return; }
        if (_source is not null && key.Source != _source) { lease.Dispose(); return; }
        if (key.SampleIntervalMilliseconds != _sampleIntervalMilliseconds) { lease.Dispose(); return; }
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => PublishLease(key, lease, state, isCurrent))); }
            catch (InvalidOperationException) { lease.Dispose(); }
            return;
        }
        SetFrameLease(key, lease);
        SetFrameState(key.TimestampMilliseconds / 1000.0, state);
    }

    internal void PublishFailure(FilmstripCacheKey key, Func<bool>? isCurrent = null)
    {
        if (isCurrent is not null && !isCurrent()) return;
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => PublishFailure(key, isCurrent))); }
            catch (InvalidOperationException) { }
            return;
        }
        if ((_source is not null && key.Source != _source)
            || key.SampleIntervalMilliseconds != _sampleIntervalMilliseconds)
            return;
        SetFrameState(key.TimestampMilliseconds / 1000.0, FilmstripFrameVisualState.Failed);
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

        // Keep the same time-to-client transform as TimelineControl. Prepared
        // frames are positioned by their exact timestamp; whole-second iteration
        // cannot represent the fractional sample interval used by the extractor.
        using var marker = new Pen(Color.FromArgb(45, 45, 45));
        foreach (var lease in _leases.Values)
        {
            var timestampSeconds = lease.Frame.TimestampSeconds;
            var centerX = (int)Math.Round((timestampSeconds - _viewStartSeconds) * _pixelsPerSecond);
            if (centerX + ThumbnailWidth / 2 < 0 || centerX - ThumbnailWidth / 2 >= bounds.Width) continue;
            var timestampMilliseconds = (long)Math.Round(timestampSeconds * 1000);
            var state = _states.GetValueOrDefault(timestampMilliseconds, FilmstripFrameVisualState.Ready);
            var tile = GetThumbnailBounds(timestampSeconds);
            if (!lease.Frame.IsDisposed)
            {
                e.Graphics.DrawImage(lease.Frame.Image, tile);
                if (_selectedTimestampMilliseconds == timestampMilliseconds)
                {
                    using var selectedPen = new Pen(SystemColors.Highlight, 2);
                    e.Graphics.DrawRectangle(selectedPen, tile);
                    TextRenderer.DrawText(e.Graphics, $"{timestampSeconds:0.###} s", Font,
                        new Rectangle(tile.X, tile.Bottom - 18, tile.Width, 18),
                        Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
                }
            }
        }

        foreach (var stateEntry in _states)
        {
            var timestampMilliseconds = stateEntry.Key;
            var timestampSeconds = timestampMilliseconds / 1000.0;
            var centerX = (int)Math.Round((timestampSeconds - _viewStartSeconds) * _pixelsPerSecond);
            if (centerX + ThumbnailWidth / 2 < 0 || centerX - ThumbnailWidth / 2 >= bounds.Width) continue;
            if (_leases.ContainsKey(timestampMilliseconds)) continue;

            var state = _unavailable ? FilmstripFrameVisualState.Unavailable : stateEntry.Value;
            var tile = GetThumbnailBounds(timestampSeconds);
            using var fill = new SolidBrush(GetStateColor(state));
            e.Graphics.FillRectangle(fill, tile);
            e.Graphics.DrawLine(marker, centerX, tile.Top, centerX, tile.Bottom);
            if (_selectedTimestampMilliseconds == timestampMilliseconds)
            {
                using var selectedPen = new Pen(SystemColors.Highlight, 2);
                e.Graphics.DrawRectangle(selectedPen, tile);
            }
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
            _leaseOrder.Clear();
        }
        base.Dispose(disposing);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _leases.Count == 0) return;

        var selected = _leases.Values.Reverse()
            .Where(lease => !lease.Frame.IsDisposed)
            .FirstOrDefault(lease => GetThumbnailBounds(lease.Frame.TimestampSeconds).Contains(e.Location));
        if (selected is null) return;

        _selectedTimestampMilliseconds = (long)Math.Round(selected.Frame.TimestampSeconds * 1000);
        Invalidate();
        FrameSelected?.Invoke(selected.Frame.TimestampSeconds);
    }

    private Rectangle GetThumbnailBounds(double timestampSeconds)
    {
        var centerX = (int)Math.Round((timestampSeconds - _viewStartSeconds) * _pixelsPerSecond);
        return new Rectangle(
            centerX - ThumbnailWidth / 2,
            Math.Max(0, (ClientSize.Height - ThumbnailHeight) / 2),
            ThumbnailWidth,
            ThumbnailHeight);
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
