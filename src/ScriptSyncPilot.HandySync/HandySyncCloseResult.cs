namespace ScriptSyncPilot.HandySync;

internal readonly record struct HandySyncCloseResult(
    bool ShouldClose,
    string? SettingsError = null,
    bool AlreadyRequested = false);

internal readonly record struct HandySyncShutdownResult(
    bool Completed,
    bool TimedOut,
    bool AlreadyRequested);
