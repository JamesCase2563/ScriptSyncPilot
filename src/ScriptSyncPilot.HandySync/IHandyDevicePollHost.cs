namespace ScriptSyncPilot.HandySync;

internal sealed record DevicePollSnapshot(
    int OffsetEditVersion,
    int StrokeEditVersion,
    bool OffsetBeingAdjusted,
    bool StrokeBeingAdjusted,
    bool HasDeviceSlider,
    bool OffsetWritePending,
    bool StrokeWritePending,
    bool OffsetWriteFailed,
    bool StrokeWriteFailed,
    int? LastDeviceOffset,
    HandyApiClient.SliderStroke? LastDeviceStroke);

internal interface IHandyDevicePollHost
{
    DevicePollSnapshot CapturePollSnapshot();
    void AdoptOffset(int value, bool changedExternally);
    void AdoptStroke(HandyApiClient.SliderStroke value, bool changedExternally);
    void MarkOffsetApplied();
    void MarkStrokeApplied();
    void MarkOffsetUnknown();
    void MarkStrokeUnknown();
    void UpdateTemperature(DeviceTemperatureBand band, double? temperature);
    void ReportPollFailure(string endpoint, Exception error, int failureCount);
    void Log(string message);
}
