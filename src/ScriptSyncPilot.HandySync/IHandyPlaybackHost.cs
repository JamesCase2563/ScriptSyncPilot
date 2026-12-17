namespace ScriptSyncPilot.HandySync;

internal interface IHandyPlaybackHost
{
    void SetPlaybackPosition(double seconds);
    void SetPlaybackDuration(double seconds);
    void Log(string message);
}
