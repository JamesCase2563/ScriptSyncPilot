using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.HandySync;

internal interface IHandyPlaybackHost
{
    string MpvPipe { get; }
    bool HasScript { get; }
    bool IsPlaybackClosing { get; }
    void OnMpvDurationChanged(MpvSession session, double seconds);
    void OnMpvDisconnected(MpvSession session);
    Task StopPlaybackDeviceAsync(HandyApiClient client);
    Task RestorePlaybackScriptAsync(HandyApiClient client);
    long DeviceTimeMs(double positionSeconds);
    long EstimatedServerTimeMs();
    void SetPlaybackPosition(double seconds);
    void SetPlaybackDuration(double seconds);
    void Log(string message);
}
