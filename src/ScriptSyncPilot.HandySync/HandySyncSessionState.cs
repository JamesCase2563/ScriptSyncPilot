namespace ScriptSyncPilot.HandySync;

internal enum HandySyncConnectionPhase { Disconnected, Connecting, Connected, Disconnecting }

internal sealed record HandySyncSessionViewState(
    bool IsAttached,
    bool IsConnected,
    bool IsPlaying,
    bool IsClosing,
    string Status)
{
    public long Revision { get; init; }
    public HandySyncConnectionPhase ConnectionPhase { get; init; }
    public bool IsReady { get; init; }
    public bool IsDisconnectPending { get; init; }
    public bool HasScript { get; init; }
    public string ScriptPath { get; init; } = "";
    public long ScriptVersion { get; init; }
    public HandySyncWaveformData? Waveform { get; init; }
    public double PlaybackPositionSeconds { get; init; }
    public double PlaybackDurationSeconds { get; init; }
    public bool CanConnect { get; init; }
    public bool CanDisconnect { get; init; }
    public bool CanAttach { get; init; }
    public bool CanDetach { get; init; }
    public bool CanPlay { get; init; }
    public bool CanPause { get; init; }
    public int OffsetMilliseconds { get; init; }
    public int StrokeMinimumPercent { get; init; }
    public int StrokeMaximumPercent { get; init; } = 100;
    public HandySyncValueHealth OffsetHealth { get; init; }
    public HandySyncValueHealth StrokeHealth { get; init; }
    public double? StrokeMinimumMm { get; init; }
    public double? StrokeMaximumMm { get; init; }
    public HandySyncSliderSettings? SliderSettings { get; init; }
    public double? MotorTemperature { get; init; }
    public bool IsTemperatureUnavailable { get; init; }
    public DeviceTemperatureBand TemperatureBand { get; init; }
    public bool CanEditOffset { get; init; }
    public bool CanEditStroke { get; init; }
    public bool CanToggleAttachment { get; init; }
    public bool CanToggleConnection { get; init; }
    public bool CanTogglePlayback { get; init; }
}

/// <summary>Read-only state contract shared by the normal and minimal forms.</summary>
internal sealed class HandySyncSessionState
{
    private HandySyncSessionViewState _current = new(false, false, false, false, "Idle");
    private IHandySyncSessionDispatcher _dispatcher = new HandySyncSessionDispatcher();

    internal void BindDispatcher(IHandySyncSessionDispatcher dispatcher) => _dispatcher = dispatcher;

    public HandySyncSessionViewState Current => Volatile.Read(ref _current);
    public event Action<HandySyncSessionViewState>? Changed;

    public void Publish(HandySyncSessionViewState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _dispatcher.Invoke(() =>
        {
            if ((state with { Revision = 0 }) == (_current with { Revision = 0 })) return;
            var next = state with { Revision = _current.Revision + 1 };
            Volatile.Write(ref _current, next);
            Changed?.Invoke(next);
        });
    }
}
