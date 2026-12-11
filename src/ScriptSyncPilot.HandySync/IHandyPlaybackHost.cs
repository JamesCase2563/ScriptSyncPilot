using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.HandySync;

internal interface IHandyPlaybackHost
{
    string MpvPipe { get; }
    bool HasScript { get; }
    bool IsPlaybackClosing { get; }
    void SetMpvAttachInProgress(bool inProgress);
    void SetMpvSessionAttached(bool attached, bool paused);
    void SetMpvSessionDisconnected();
    void SetMpvDetaching(bool detaching);
    Task OnMpvPauseChangedAsync(MpvSession session, bool paused);
    void OnMpvPositionChanged(MpvSession session, double seconds);
    void OnMpvDurationChanged(MpvSession session, double seconds);
    void OnMpvSpeedChanged(MpvSession session);
    void OnMpvDisconnected(MpvSession session);
    Task DetachMpvAsync();
    Task StopPlaybackDeviceAsync(HandyApiClient client);
    Task RestorePlaybackScriptAsync(HandyApiClient client);
    long DeviceTimeMs(double positionSeconds);
    long EstimatedServerTimeMs();
    bool PlaybackReady { get; }
    void SetPlaybackReady(bool ready);
    string? ConsumePlaybackFailureStatus();
    void SetPlaybackAttached(bool attached);
    void SetPlaybackControls(bool canAttach, bool canDetach, bool canPlay, bool canPause);
    void SetPlaybackPosition(double seconds);
    void SetPlaybackDuration(double seconds);
    void SetPlaybackSpeed(double? speed);
    void SetPlaybackFailure(string status);
    void Log(string message);
}
