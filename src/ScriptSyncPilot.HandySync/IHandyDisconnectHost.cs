namespace ScriptSyncPilot.HandySync;

internal interface IHandyDisconnectHost
{
    void ReportDisconnectFailure(Exception error);
}
