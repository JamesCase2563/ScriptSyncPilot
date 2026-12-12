using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.HandySync;

internal interface IHandyPlaybackHost
{
    string MpvPipe { get; }
    bool HasScript { get; }
    bool IsPlaybackClosing { get; }
    void SetMpvSessionAttached(bool attached, bool paused);
    void SetMpvSessionDisconnected();
    void OnMpvDurationChanged(MpvSession session, double seconds);
    void OnMpvDisconnected(MpvSession session);
    Task StopPlaybackDeviceAsync(HandyApiClient client);
    Task RestorePlaybackScriptAsync(HandyApiClient client);
    long DeviceTimeMs(double positionSeconds);
    long EstimatedServerTimeMs();
    bool PlaybackReady { get; }
    void SetPlaybackReady(bool ready);
    void SetPlaybackControls(bool canAttach, bool canDetach, bool canPlay, bool canPause);
    void SetPlaybackPosition(double seconds);
    void SetPlaybackDuration(double seconds);
    void SetPlaybackSpeed(double? speed);
    void SetPlaybackFailure(string status);
    void Log(string message);
}
