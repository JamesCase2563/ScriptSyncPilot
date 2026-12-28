using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.FunscriptEditor;

/// <summary>The player operations and observations used by the editor playback workflow.</summary>
internal interface IEditorPlaybackAdapter : IDisposable
{
    event Action<double>? PositionChanged;
    event Action<bool>? PauseChanged;
    event Action<double>? DurationChanged;
    event Action<double>? SpeedChanged;
    event Action<double?>? FrameRateChanged;
    event Action? Disconnected;

    bool IsPaused { get; }
    double PositionSeconds { get; }
    double DurationSeconds { get; }
    double? Speed { get; }
    double? FrameRate { get; }

    Task AttachAsync(string pipe, CancellationToken cancellationToken);
    Task SeekAsync(double seconds, CancellationToken cancellationToken);
    Task<double> GetPositionAsync(CancellationToken cancellationToken);
    Task<double?> GetFrameRateAsync(CancellationToken cancellationToken);
    Task SeekRelativeAsync(double deltaSeconds, CancellationToken cancellationToken);
    Task StepFrameAsync(bool forward, CancellationToken cancellationToken);
    Task SetPauseAsync(bool paused, CancellationToken cancellationToken);
    Task SetSpeedAsync(double speed, CancellationToken cancellationToken);
    Task SetPlayDirectionAsync(bool forward, CancellationToken cancellationToken);
}

/// <summary>Adapts the existing mpv IPC session to the editor playback contract.</summary>
internal sealed class MpvPlaybackAdapter : IEditorPlaybackAdapter
{
    private readonly MpvSession _session;

    public MpvPlaybackAdapter() : this(new MpvSession()) { }

    internal MpvPlaybackAdapter(MpvSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _session.PositionChanged += OnPositionChanged;
        _session.PauseChanged += OnPauseChanged;
        _session.DurationChanged += OnDurationChanged;
        _session.SpeedChanged += OnSpeedChanged;
        _session.FrameRateChanged += OnFrameRateChanged;
        _session.Disconnected += OnDisconnected;
    }

    // Kept internal for the editor tests that inject protocol observations and failures.
    internal MpvSession UnderlyingSession => _session;

    public event Action<double>? PositionChanged;
    public event Action<bool>? PauseChanged;
    public event Action<double>? DurationChanged;
    public event Action<double>? SpeedChanged;
    public event Action<double?>? FrameRateChanged;
    public event Action? Disconnected;

    public bool IsPaused => _session.IsPaused;
    public double PositionSeconds => _session.PositionSeconds;
    public double DurationSeconds => _session.DurationSeconds;
    public double? Speed => _session.Speed;
    public double? FrameRate => _session.FrameRate;

    public Task AttachAsync(string pipe, CancellationToken cancellationToken) => _session.AttachAsync(pipe, cancellationToken);
    public Task SeekAsync(double seconds, CancellationToken cancellationToken) => _session.SeekAsync(seconds, cancellationToken);
    public Task<double> GetPositionAsync(CancellationToken cancellationToken) => _session.GetPositionAsync(cancellationToken);
    public Task<double?> GetFrameRateAsync(CancellationToken cancellationToken) => _session.GetFrameRateAsync(cancellationToken);
    public Task SeekRelativeAsync(double deltaSeconds, CancellationToken cancellationToken) => _session.SeekRelativeAsync(deltaSeconds, cancellationToken);
    public Task StepFrameAsync(bool forward, CancellationToken cancellationToken) => _session.StepFrameAsync(forward, cancellationToken);
    public Task SetPauseAsync(bool paused, CancellationToken cancellationToken) => _session.SetPauseAsync(paused, cancellationToken);
    public Task SetSpeedAsync(double speed, CancellationToken cancellationToken) => _session.SetSpeedAsync(speed, cancellationToken);
    public Task SetPlayDirectionAsync(bool forward, CancellationToken cancellationToken) => _session.SetPlayDirectionAsync(forward, cancellationToken);

    public void Dispose()
    {
        _session.PositionChanged -= OnPositionChanged;
        _session.PauseChanged -= OnPauseChanged;
        _session.DurationChanged -= OnDurationChanged;
        _session.SpeedChanged -= OnSpeedChanged;
        _session.FrameRateChanged -= OnFrameRateChanged;
        _session.Disconnected -= OnDisconnected;
        _session.Dispose();
        PositionChanged = null;
        PauseChanged = null;
        DurationChanged = null;
        SpeedChanged = null;
        FrameRateChanged = null;
        Disconnected = null;
    }

    private void OnPositionChanged(double value) => PositionChanged?.Invoke(value);
    private void OnPauseChanged(bool value) => PauseChanged?.Invoke(value);
    private void OnDurationChanged(double value) => DurationChanged?.Invoke(value);
    private void OnSpeedChanged(double value) => SpeedChanged?.Invoke(value);
    private void OnFrameRateChanged(double? value) => FrameRateChanged?.Invoke(value);
    private void OnDisconnected() => Disconnected?.Invoke();
}
