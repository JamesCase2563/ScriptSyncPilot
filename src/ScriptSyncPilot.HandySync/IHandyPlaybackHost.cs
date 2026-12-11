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
    void SetPlaybackAttached(bool attached);
    void SetPlaybackControls(bool canAttach, bool canDetach, bool canPlay, bool canPause);
    void SetPlaybackPosition(double seconds);
    void SetPlaybackDuration(double seconds);
    void SetPlaybackSpeed(double? speed);
    void SetPlaybackFailure(string status);
    void Log(string message);
}
