namespace ScriptSyncPilot.HandySync;

internal interface IHandySyncSessionView
{
    bool IsAdjustingOffset => false;
    bool IsAdjustingStroke => false;
    void OnSessionStateChanged(HandySyncSessionViewState state);
    void OnSessionLogMessage(string message);
}
