namespace ScriptSyncPilot.HandySync;

// Selection receipt; presentation data is published through the session view state.
internal sealed record HandySyncScriptLoadResult(string Path, long Version, Task SetupCompletion);
