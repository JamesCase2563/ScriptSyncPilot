namespace ScriptSyncPilot.HandySync;

internal interface IHandySyncSessionView
{
    void OnSessionStateChanged(HandySyncSessionViewState state);
    void OnSessionLogMessage(string message);
}
