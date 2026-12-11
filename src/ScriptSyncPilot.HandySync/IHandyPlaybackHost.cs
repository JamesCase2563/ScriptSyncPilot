namespace ScriptSyncPilot.HandySync;

internal interface IHandyPlaybackHost
{
    void SetPlaybackAttached(bool attached);
    void SetPlaybackControls(bool canAttach, bool canDetach, bool canPlay, bool canPause);
    void SetPlaybackPosition(double seconds);
    void SetPlaybackDuration(double seconds);
    void SetPlaybackSpeed(double? speed);
    void SetPlaybackFailure(string status);
    void Log(string message);
}
