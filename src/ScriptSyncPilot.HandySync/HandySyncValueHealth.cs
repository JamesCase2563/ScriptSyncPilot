namespace ScriptSyncPilot.HandySync;

internal enum HandySyncValueHealth
{
    Offline, Pending, Applied, ChangedExternally, NotApplied, NotConfirmed, Unknown,
    FirmwareUnknown, UnsupportedFirmware, FirmwareUpdateRequired, NoSlider, CapabilitiesUnavailable
}

internal sealed record HandySyncSliderSettings(double PhysicalMinimumMm, double PhysicalMaximumMm,
    double MinimumSpeedMmPerSecond, double MaximumSpeedMmPerSecond);

internal static class HandySyncValueHealthPresentation
{
    public static string DisplayText(this HandySyncValueHealth health) => health switch
    {
        HandySyncValueHealth.Offline => "not connected",
        HandySyncValueHealth.Pending => "pending",
        HandySyncValueHealth.Applied => "applied",
        HandySyncValueHealth.ChangedExternally => "changed by another app",
        HandySyncValueHealth.NotApplied => "not applied",
        HandySyncValueHealth.NotConfirmed => "not confirmed",
        HandySyncValueHealth.Unknown => "device values unknown",
        HandySyncValueHealth.FirmwareUnknown => "firmware unknown",
        HandySyncValueHealth.UnsupportedFirmware => "unsupported firmware",
        HandySyncValueHealth.FirmwareUpdateRequired => "firmware update required",
        HandySyncValueHealth.NoSlider => "no slider",
        HandySyncValueHealth.CapabilitiesUnavailable => "capabilities unavailable",
        _ => throw new ArgumentOutOfRangeException(nameof(health))
    };
}
