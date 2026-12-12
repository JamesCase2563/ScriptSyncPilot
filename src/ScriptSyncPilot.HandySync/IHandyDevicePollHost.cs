namespace ScriptSyncPilot.HandySync;

internal readonly record struct DevicePollSnapshot(bool OffsetBeingAdjusted, bool StrokeBeingAdjusted);

internal interface IHandyDevicePollHost
{
    void EnableDeviceControls(bool hasSlider);
    void ShowSliderSettings(HandyApiClient.SliderSettings? settings);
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
