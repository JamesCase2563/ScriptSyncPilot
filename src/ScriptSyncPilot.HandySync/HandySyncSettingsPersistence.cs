using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.HandySync;

/// <summary>UI-owned preferences gathered explicitly; credentials/pipe inputs are passed separately.</summary>
internal sealed record HandySyncUiPreferences(
    int? MinimalWindowX,
    int? MinimalWindowY,
    bool SpeedColoringEnabled,
    SegmentSpeedScaleMode SpeedScaleMode,
    double ManualSpeedMinimumPpS,
    double ManualSpeedMaximumPpS);

/// <summary>Combines accepted session values and explicit UI input using the existing settings model/serializer.</summary>
internal sealed class HandySyncSettingsPersistence
{
    private readonly AppSettings _settings;
    private readonly Action<AppSettings> _save;

    public HandySyncSettingsPersistence(AppSettings settings, Action<AppSettings> save)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _save = save ?? throw new ArgumentNullException(nameof(save));
    }

    public void Prepare(HandySyncSessionViewState session, HandySyncUiPreferences preferences,
        string connectionKey, string mpvPipe)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(preferences);
        // Keep the existing model/protector/key entries and its save-failure retry semantics.
        _settings.ConnectionKey = connectionKey;
        _settings.MpvIpcPipe = mpvPipe;
        if (session.HasScript) _settings.LastScriptPath = session.ScriptPath;
        _settings.DeviceOffsetMs = session.OffsetMilliseconds;
        _settings.StrokeMinPercent = session.StrokeMinimumPercent;
        _settings.StrokeMaxPercent = session.StrokeMaximumPercent;
        _settings.MinimalWindowX = preferences.MinimalWindowX;
        _settings.MinimalWindowY = preferences.MinimalWindowY;
        _settings.SpeedColoringEnabled = preferences.SpeedColoringEnabled;
        _settings.SpeedScaleMode = preferences.SpeedScaleMode;
        _settings.ManualSpeedMinimumPpS = preferences.ManualSpeedMinimumPpS;
        _settings.ManualSpeedMaximumPpS = preferences.ManualSpeedMaximumPpS;
    }

    public void Save() => _save(_settings);
}
