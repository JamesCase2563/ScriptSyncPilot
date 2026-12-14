namespace ScriptSyncPilot.HandySync;

internal readonly record struct DevicePollSnapshot(bool OffsetBeingAdjusted, bool StrokeBeingAdjusted);

internal interface IHandyDevicePollHost
{
    DevicePollSnapshot CapturePollSnapshot();
    void ReportPollFailure(string endpoint, Exception error, int failureCount);
    void Log(string message);
}
