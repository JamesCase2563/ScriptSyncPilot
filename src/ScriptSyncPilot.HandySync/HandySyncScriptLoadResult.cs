using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.HandySync;

// The existing waveform adapter consumes the accepted script until M3 publishes read-only waveform data.
internal sealed record HandySyncScriptLoadResult(Funscript Script, string Path, long Version, bool RequiresDeviceSetup);
