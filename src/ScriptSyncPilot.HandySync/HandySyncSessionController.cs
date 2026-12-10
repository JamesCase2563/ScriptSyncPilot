namespace ScriptSyncPilot.HandySync;

/// <summary>
/// Shared command boundary for the normal and minimal views. The current
/// MainForm supplies the existing lifecycle implementations; the controller
/// owns the public session surface so a second view never reaches into form
/// controls or creates a competing session.
/// </summary>
internal sealed class HandySyncSessionController
{
    private readonly Func<Task> _attachMpv;
    private readonly Func<Task> _detachMpv;
    private readonly Func<Task<bool>> _connectHandy;
    private readonly Func<Task> _disconnectHandy;
    private readonly Func<bool, Task> _setVideoPaused;
    private readonly Action<int> _setOffset;
    private readonly Action<int, int> _setStrokeRange;

    public HandySyncSessionController(
        HandySyncSessionState state,
        Func<Task> attachMpv,
        Func<Task> detachMpv,
        Func<Task<bool>> connectHandy,
        Func<Task> disconnectHandy,
        Func<bool, Task> setVideoPaused,
        Action<int> setOffset,
        Action<int, int> setStrokeRange)
    {
        State = state ?? throw new ArgumentNullException(nameof(state));
        _attachMpv = attachMpv ?? throw new ArgumentNullException(nameof(attachMpv));
        _detachMpv = detachMpv ?? throw new ArgumentNullException(nameof(detachMpv));
        _connectHandy = connectHandy ?? throw new ArgumentNullException(nameof(connectHandy));
        _disconnectHandy = disconnectHandy ?? throw new ArgumentNullException(nameof(disconnectHandy));
        _setVideoPaused = setVideoPaused ?? throw new ArgumentNullException(nameof(setVideoPaused));
        _setOffset = setOffset ?? throw new ArgumentNullException(nameof(setOffset));
        _setStrokeRange = setStrokeRange ?? throw new ArgumentNullException(nameof(setStrokeRange));
    }

    public HandySyncSessionState State { get; }

    public Task AttachMpvAsync() => _attachMpv();
    public Task DetachMpvAsync() => _detachMpv();
    public Task<bool> ConnectHandyAsync() => _connectHandy();
    public Task DisconnectHandyAsync() => _disconnectHandy();
    public Task SetVideoPausedAsync(bool paused) => _setVideoPaused(paused);
    public void SetOffset(int milliseconds) => _setOffset(milliseconds);
    public void SetStrokeRange(int minimumPercent, int maximumPercent) => _setStrokeRange(minimumPercent, maximumPercent);
}
