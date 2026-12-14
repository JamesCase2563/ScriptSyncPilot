namespace ScriptSyncPilot.HandySync;

internal enum HandySyncConnectionPhase { Disconnected, Connecting, Connected, Disconnecting }

internal sealed record HandySyncSessionViewState(
    bool IsAttached,
    bool IsConnected,
    bool IsPlaying,
    bool IsClosing,
    string Status)
{
    public HandySyncConnectionPhase ConnectionPhase { get; init; }
    public bool IsReady { get; init; }
    public bool HasScript { get; init; }
    public string ScriptPath { get; init; } = "";
    public long ScriptVersion { get; init; }
    public bool CanConnect { get; init; }
    public bool CanDisconnect { get; init; }
    public bool CanAttach { get; init; }
    public bool CanDetach { get; init; }
    public bool CanPlay { get; init; }
    public bool CanPause { get; init; }
    public int OffsetMilliseconds { get; init; }
    public int StrokeMinimumPercent { get; init; }
    public int StrokeMaximumPercent { get; init; } = 100;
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

    public HandySyncSessionViewState Current => _current;
    public event Action<HandySyncSessionViewState>? Changed;

    public void Publish(HandySyncSessionViewState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state == _current) return;
        _current = state;
        Changed?.Invoke(state);
    }
}
