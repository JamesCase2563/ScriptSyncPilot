namespace ScriptSyncPilot.HandySync;

internal sealed record HandySyncSessionViewState(
    bool IsAttached,
    bool IsConnected,
    bool IsPlaying,
    bool IsClosing,
    string Status);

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
