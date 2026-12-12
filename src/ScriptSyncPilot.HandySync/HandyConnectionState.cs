namespace ScriptSyncPilot.HandySync;

internal sealed record HandyConnectionState(
    long Generation,
    bool IsConnecting,
    bool IsConnected,
    bool IsReady,
    bool HasDeviceSlider,
    long InstalledScriptVersion,
    string Status,
    string? Failure);
