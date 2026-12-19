namespace ScriptSyncPilot.HandySync;

internal readonly record struct HandySyncCloseResult(
    bool ShouldClose,
    string? SettingsError = null,
    bool AlreadyRequested = false);
