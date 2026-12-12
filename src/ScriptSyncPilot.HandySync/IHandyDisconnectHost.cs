namespace ScriptSyncPilot.HandySync;

internal interface IHandyDisconnectHost
{
    void SetDisconnectingState();
    void SetDisconnectCompletedState(string status);
    void SetDisconnectPendingState();
    void ReportDisconnectFailure(Exception error);
}
