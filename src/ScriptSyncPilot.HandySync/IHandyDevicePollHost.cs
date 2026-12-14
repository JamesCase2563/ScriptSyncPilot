namespace ScriptSyncPilot.HandySync;

internal interface IHandyDevicePollHost
{
    void ReportPollFailure(string endpoint, Exception error, int failureCount);
    void Log(string message);
}
