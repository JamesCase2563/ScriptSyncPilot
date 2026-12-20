using ScriptSyncPilot.Common;

using System.Diagnostics;

namespace ScriptSyncPilot.HandySync;

/// <summary>
/// Owns shared session resources and playback ordering for the normal and minimal views.
/// UI hosts provide inputs and render state; all mpv playback paths share this implementation.
/// </summary>
internal sealed class HandySyncSessionController : IDisposable
{
    internal readonly record struct DisconnectPreparation(HandyApiClient? Client, bool ShouldStopDevice);
    internal readonly record struct DisconnectDrainResult(Task GateWait, bool TimedOut);
    public readonly System.Windows.Forms.Timer SyncTimer = new() { Interval = 3000 };
    public readonly System.Windows.Forms.Timer DevicePollTimer = new() { Interval = 5000 };
    public readonly SemaphoreSlim DeviceCommandGate = new(1, 1);
    public readonly SemaphoreSlim SessionTransitionGate = new(1, 1);
    public readonly CancellationTokenSource LifetimeCts = new();
    public CancellationTokenSource? OffsetWriteCts;
    public CancellationTokenSource? StrokeWriteCts;
    public bool DeviceControlsSupported;
    public bool HasDeviceSlider = true;
    public bool DevicePollBusy;
    public int DevicePollTick;
    public int OffsetEditVersion;
    public int StrokeEditVersion;
    public int OffsetInitialReadEditVersion;
    public int StrokeInitialReadEditVersion;
    public bool OffsetInitialReadFailed;
    public bool StrokeInitialReadFailed;
    public bool OffsetWriteFailed;
    public bool StrokeWriteFailed;
    public readonly Dictionary<string, int> PollFailureCounts = new();
    // Successful reads reset failure streaks even when active edits defer display recovery.
    private bool _offsetPollRecoveryPending;
    private bool _strokePollRecoveryPending;
    public bool OffsetWriteInFlight;
    public bool StrokeWriteInFlight;
    public int? LastDeviceOffset;
    public HandyApiClient.SliderStroke? LastDeviceStroke;
    public double? StrokeMinAbsolute;
    public double? StrokeMaxAbsolute;
    public double? TemperatureHighTrigger;
    public double? TemperatureHysteresis;
    public DeviceTemperatureBand TemperatureBand = DeviceTemperatureBand.Normal;
    public long ClockOffsetMs;
    public long ScriptVersion => _scripts.Version;
    private HandyApiClient? _installedScriptClient;
    public HandyApiClient? InstalledScriptClient { get => _installedScriptClient; set => CommitState(() => _installedScriptClient = value); }
    private long _installedScriptVersion = -1;
    public long InstalledScriptVersion { get => _installedScriptVersion; set => CommitState(() => _installedScriptVersion = value); }

    private readonly AppSettings _settings;
    private readonly Action<string> _log;
    private readonly HandySyncScriptWorkflow _scripts;
    private readonly TimeSpan _disconnectDrainTimeout;
    private readonly HandySyncSettingsPersistence _settingsPersistence;
    private readonly bool _settingsCanBeSaved;
    private bool _closeAttemptInProgress;
    private readonly Func<string, HandyApiClient> _createHandyClient;
    private readonly HandySyncConnectionWorkflow _connection;
    private readonly IHandySyncSessionDispatcher _dispatcher;
    private readonly bool _ownsDispatcher;
    private readonly List<ViewRegistration> _views = [];
    private sealed class ViewRegistration(HandySyncSessionController owner, IHandySyncSessionView view, bool visible) : IHandySyncViewRegistration
    {
        public IHandySyncSessionView View { get; } = view;
        public bool Active { get; set; } = true;
        public long DeliveredRevision { get; set; } = -1;
        public bool Visible { get; set; } = visible;
        public bool OffsetAdjusting { get; set; }
        public bool StrokeAdjusting { get; set; }
        public void ClearAdjustments() => OffsetAdjusting = StrokeAdjusting = false;
        public void SetAdjusting(HandySyncSlider slider, bool adjusting) => owner.UpdateRegistration(this, () =>
        {
            if (!Visible) return;
            if (slider == HandySyncSlider.Offset) OffsetAdjusting = adjusting;
            else if (slider == HandySyncSlider.Stroke) StrokeAdjusting = adjusting;
            else throw new ArgumentOutOfRangeException(nameof(slider));
        });
        public void SetVisible(bool visible) => owner.UpdateRegistration(this, () =>
        {
            Visible = visible;
            if (!visible) ClearAdjustments();
        });
        public void Dispose() => owner.RemoveRegistration(this);
    }
    private readonly HashSet<HandyApiClient> _teardownClients = [];
    private readonly object _teardownGate = new();

    public HandySyncSessionController(
        AppSettings settings,
        Action<string> log,
        HandySyncSessionState state,
        Func<string, HandyApiClient> createHandyClient,
        IHandySyncSessionDispatcher? dispatcher = null,
        Func<string, Funscript>? loadScript = null,
        TimeSpan? disconnectDrainTimeout = null,
        HandySyncSettingsPersistence? settingsPersistence = null,
        bool settingsCanBeSaved = true)
    {
        _dispatcher = dispatcher ?? new HandySyncSessionDispatcher();
        _ownsDispatcher = dispatcher is null;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _settingsPersistence = settingsPersistence ?? new(_settings, value => value.Save());
        _settingsCanBeSaved = settingsCanBeSaved;
        State = state ?? throw new ArgumentNullException(nameof(state));
        _createHandyClient = createHandyClient ?? throw new ArgumentNullException(nameof(createHandyClient));
        _connection = new HandySyncConnectionWorkflow(this);
        _scripts = new HandySyncScriptWorkflow(this, loadScript ?? Funscript.Load);
        _disconnectDrainTimeout = disconnectDrainTimeout ?? TimeSpan.FromSeconds(60);
        State.BindDispatcher(_dispatcher);
        State.Changed += OnStateChanged;
        DevicePollTimer.Tick += async (_, _) => await PollDeviceValuesAsync();
        SyncTimer.Tick += async (_, _) => await SynchronizePlaybackAsync();
        PublishViewState();
    }

    public HandySyncSessionState State { get; }
    internal void Log(string message) => _log(message);
    public Funscript? SelectedScript => _scripts.Script;
    public string SelectedScriptPath => _scripts.Path;
    private string? _disconnectCompletionStatus;
    public string? DisconnectCompletionStatus => _disconnectCompletionStatus;
    private bool _disconnectPending;
    internal bool RetainDisconnectFailureStatus(HandyApiClient? client, long generation, string status) => CommitScriptState(() =>
    {
        if (IsClosing || HandyDisconnecting || HandyGeneration != generation || !ReferenceEquals(Handy, client)) return false;
        _disconnectCompletionStatus = status;
        _ready = false;
        _status = status;
        return true;
    });
    private bool _ready;
    private bool _isConnecting;
    private bool _devicePrepared;
    private bool _attached;
    private bool _controlsAvailable = true;
    private bool _strokeAvailable = true;
    private int _offsetMilliseconds;
    private int _strokeMinimumPercent;
    private int _strokeMaximumPercent = 100;
    private string _status = "Idle";
    private HandySyncValueHealth _offsetHealth;
    private HandySyncValueHealth _strokeHealth;
    private HandySyncSliderSettings? _sliderSettings;
    private double? _motorTemperature;
    private bool _temperatureUnavailable;
    public bool PlaybackReady => _ready && !IsClosing && !HandyDisconnecting && Handy is not null
        && SelectedScript is not null && ReferenceEquals(InstalledScriptClient, Handy) && InstalledScriptVersion == ScriptVersion;

    public HandySyncScriptLoadResult? LoadScript(string path) => _scripts.LoadScript(path);
    internal void LoadSavedScriptIfPresent(string path)
    {
        if (!string.IsNullOrEmpty(path) && File.Exists(path))
            LoadScript(path);
    }
    public void SelectScript(Funscript script, string path) => _scripts.SelectScript(script, path);

    internal bool CanLoadScript => _disposed == 0 && !IsClosing && !LifetimeCts.IsCancellationRequested;
    internal T ReadScriptState<T>(Func<T> read) => _dispatcher.Invoke(read);
    internal T CommitScriptState<T>(Func<T> change) => _dispatcher.Invoke(() =>
    {
        var result = change();
        PublishViewStateCore();
        return result;
    });
    internal bool RecordInstalledScript(HandyApiClient client, long version, CancellationToken token) => CommitDeviceState(client, () =>
    {
        _installedScriptClient = client;
        _installedScriptVersion = version;
    }, () => CanLoadScript && !token.IsCancellationRequested);
    internal Task ResumeAfterScriptSetupAsync(HandyApiClient client, long version) => Mpv is { IsPaused: false } session
        ? HandleMpvPauseChangedAsync(session, client, version) : Task.CompletedTask;
    internal Task DisconnectAfterScriptFailureAsync(HandyApiClient client) => IsCurrentHandyClient(client)
        ? DisconnectHandyAsync() : Task.CompletedTask;
    internal void ReportDeviceStopFailure(Exception error) => Log(error is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException
        ? $"Could not stop Handy playback: {error.Message}"
        : "Could not stop Handy playback: request failed; device state is unknown.");

    public void SetPlaybackReady(bool ready) => CommitState(() => _ready = ready);
    public void SetAttachmentObserved(bool attached) => CommitState(() => _attached = attached);
    public Task<long?> CompleteDevicePreparationAsync(HandyApiClient client) => _scripts.CompletePreparationAsync(client);
    public bool CompleteDevicePreparation(HandyApiClient? expectedClient = null) => CommitScriptState(() =>
    {
        var client = expectedClient ?? Handy;
        if (!CanLoadScript || !IsCurrentHandyClient(client)) return false;
        _devicePrepared = true;
        _ready = SelectedScript is not null && ReferenceEquals(_installedScriptClient, client)
            && _installedScriptVersion == ScriptVersion;
        _status = _ready ? (Mpv is null ? "Handy ready" : "Playing") : "Handy connected; script not ready";
        return _ready;
    });
    public void SetControlAvailability(bool offset, bool stroke) => CommitState(() =>
    {
        _controlsAvailable = offset;
        _strokeAvailable = stroke;
    });
    private bool SetControlAvailability(HandyApiClient client, bool offset, bool stroke) => CommitDeviceState(client, () =>
    {
        _controlsAvailable = offset;
        _strokeAvailable = stroke;
    });
    public void AcceptOffset(int value, HandySyncValueHealth? health = null) => CommitState(() =>
    {
        _offsetMilliseconds = Math.Clamp(value, -1000, 1000);
        _settings.DeviceOffsetMs = _offsetMilliseconds;
        if (health is { } current) _offsetHealth = current;
    });
    public void AcceptStroke(int minimum, int maximum, HandySyncValueHealth? health = null) => CommitState(() =>
    {
        (_strokeMinimumPercent, _strokeMaximumPercent) = DeviceControlLogic.NormalizeStrokeRange(minimum, maximum);
        _settings.StrokeMinPercent = _strokeMinimumPercent;
        _settings.StrokeMaxPercent = _strokeMaximumPercent;
        if (health is { } current) _strokeHealth = current;
    });
    public void SetStatus(string status) => CommitState(() => _status = status);

    private void SetOffsetHealth(HandySyncValueHealth health) => CommitState(() => _offsetHealth = health);
    private void SetStrokeHealth(HandySyncValueHealth health) => CommitState(() => _strokeHealth = health);
    private void AcceptDeviceStroke(HandyApiClient.SliderStroke stroke, HandySyncValueHealth health) => CommitState(() =>
    {
        StrokeMinAbsolute = stroke.MinAbsolute;
        StrokeMaxAbsolute = stroke.MaxAbsolute;
        AcceptStroke(DeviceControlLogic.FromRelativeStroke(stroke.Min), DeviceControlLogic.FromRelativeStroke(stroke.Max), health);
    });
    private void SetFirmwareHealth(HandySyncValueHealth health) => CommitState(() =>
    {
        _controlsAvailable = _strokeAvailable = false;
        _offsetHealth = _strokeHealth = health;
    });
    private void SetSliderSettings(HandyApiClient.SliderSettings? settings) => CommitState(() =>
    {
        TemperatureHighTrigger = settings?.TemperatureHighTrigger;
        TemperatureHysteresis = settings?.TemperatureHysteresis;
        _sliderSettings = settings is null ? null : new(settings.PhysicalMinMm, settings.PhysicalMaxMm,
            settings.MinSpeedMmPerSecond, settings.MaxSpeedMmPerSecond);
    });
    private void ResetDevicePresentation()
    {
        _offsetHealth = _strokeHealth = HandySyncValueHealth.Offline;
        StrokeMinAbsolute = StrokeMaxAbsolute = null;
        _sliderSettings = null;
        TemperatureHighTrigger = TemperatureHysteresis = null;
        _motorTemperature = null;
        _temperatureUnavailable = false;
        TemperatureBand = DeviceTemperatureBand.Normal;
    }
    private void SetDisconnectPending() => CommitState(() =>
    {
        if (!HandyDisconnecting) return;
        _disconnectPending = true;
        _status = _disconnectCompletionStatus ?? "Disconnect pending; waiting for in-flight request";
    });

    private void CommitState(Action commit) => _dispatcher.Invoke(() =>
    {
        commit();
        PublishViewStateCore();
    });

    private bool CommitDeviceState(HandyApiClient client, Action commit, Func<bool>? canCommit = null) => _dispatcher.Invoke(() =>
    {
        if (!IsCurrentHandyClient(client) || canCommit?.Invoke() == false) return false;
        commit();
        PublishViewStateCore();
        return true;
    });

    // The single projection uses application facts, never a view's Enabled/value/text properties.
    public void PublishViewState() => _dispatcher.Invoke(PublishViewStateCore);

    private void PublishViewStateCore()
    {
        var phase = HandyDisconnecting ? HandySyncConnectionPhase.Disconnecting
            : _isConnecting ? HandySyncConnectionPhase.Connecting
            : Handy is not null && _devicePrepared ? HandySyncConnectionPhase.Connected : HandySyncConnectionPhase.Disconnected;
        var available = !IsClosing;
        var transportAvailable = available && !_mpvAttachInProgress && !_mpvDetaching;
        var canConnect = available && !_isConnecting && !HandyDisconnecting && Handy is null;
        var canDisconnect = available && !_isConnecting && !HandyDisconnecting && Handy is not null;
        var canAttach = transportAvailable && Mpv is null;
        var canDetach = transportAvailable && Mpv is not null;
        var canPlay = canDetach && !_videoTransportPending && Mpv!.IsPaused;
        var canPause = canDetach && !_videoTransportPending && !Mpv!.IsPaused;
        State.Publish(new HandySyncSessionViewState(_attached && Mpv is not null,
            phase == HandySyncConnectionPhase.Connected, _attached && Mpv is { IsPaused: false }, IsClosing, _status)
        {
            ConnectionPhase = phase, IsReady = PlaybackReady, IsDisconnectPending = _disconnectPending, HasScript = SelectedScript is not null,
            ScriptPath = SelectedScriptPath, ScriptVersion = ScriptVersion, Waveform = _scripts.Waveform,
            PlaybackPositionSeconds = _playbackPositionSeconds, PlaybackDurationSeconds = _playbackDurationSeconds,
            OffsetMilliseconds = _offsetMilliseconds, StrokeMinimumPercent = _strokeMinimumPercent, StrokeMaximumPercent = _strokeMaximumPercent,
            OffsetHealth = _offsetHealth, StrokeHealth = _strokeHealth,
            StrokeMinimumMm = StrokeMinAbsolute, StrokeMaximumMm = StrokeMaxAbsolute,
            SliderSettings = _sliderSettings, MotorTemperature = _motorTemperature,
            IsTemperatureUnavailable = _temperatureUnavailable, TemperatureBand = TemperatureBand,
            CanEditOffset = available && !HandyDisconnecting && _controlsAvailable,
            CanEditStroke = available && !HandyDisconnecting && _strokeAvailable,
            CanConnect = canConnect, CanDisconnect = canDisconnect, CanAttach = canAttach, CanDetach = canDetach,
            CanPlay = canPlay, CanPause = canPause,
            CanToggleConnection = canConnect || canDisconnect, CanToggleAttachment = canAttach || canDetach,
            CanTogglePlayback = canPlay || canPause
        });
    }
    private readonly object _shutdownGate = new();
    private Task? _shutdownTask;
    private int _disposed;
    internal Task DisposalCompleted { get; private set; } = Task.CompletedTask;

    public bool TryCreateHandyClient(string connectionKey, out HandyApiClient? client)
    {
        client = null;
        if (HandyDisconnecting || IsClosing || LifetimeCts.IsCancellationRequested) return false;
        connectionKey = connectionKey?.Trim() ?? "";
        if (!ValidateConnectionKey(connectionKey)) return false;
        if (SelectedScript is null)
        {
            Log("Cannot connect to Handy: load a funscript first.");
            SetStatus("Funscript required");
            return false;
        }

        client = _createHandyClient(connectionKey);
        return true;
    }

    private bool ValidateConnectionKey(string connectionKey)
    {
        if (!string.IsNullOrWhiteSpace(connectionKey)) return true;
        Log("Cannot connect to Handy: enter a connection key first.");
        SetStatus("Connection key required");
        return false;
    }

    internal async Task<string?> PrepareDeviceAsync(HandyApiClient client)
    {
        ReplaceHandyClient(client);
        DeviceControlsSupported = false;
        HasDeviceSlider = false;
        LastDeviceOffset = null;
        LastDeviceStroke = null;
        OffsetInitialReadFailed = false;
        StrokeInitialReadFailed = false;
        OffsetWriteFailed = false;
        StrokeWriteFailed = false;
        DevicePollTick = 0;
        SetControlAvailability(false, false);
        SetFirmwareHealth(HandySyncValueHealth.FirmwareUnknown);

        await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
        try
        {
            if (!IsCurrentHandyClient(client)) return null;
            if (!await client.IsConnectedAsync(LifetimeCts.Token))
                throw new HandyApiException("Device reports not connected. Check the connection key.");
        }
        finally { ReleaseDeviceCommandGate(client); }

        if (!IsCurrentHandyClient(client)) return null;
        Log("Handy device connected.");
        var firmware = await ReadFirmwareGateAsync(client);
        if (!IsCurrentHandyClient(client)) return null;
        if (firmware != FirmwareGateState.Supported)
        {
            Log("Handy connection stopped before API v3 setup: device control requires verified firmware v4+ with a recognized status. Use the manufacturer's official firmware guidance if an update is required.");
            return firmware switch
            {
                FirmwareGateState.UnsupportedVersion => "Firmware v4+ required",
                FirmwareGateState.UpdateRequired => "Firmware update required",
                _ => "Firmware unverified; connection stopped"
            };
        }

        await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
        try
        {
            if (!IsCurrentHandyClient(client)) return null;
            await client.SetModeAsync(mode: 1, LifetimeCts.Token);
        }
        finally { ReleaseDeviceCommandGate(client); }

        if (!IsCurrentHandyClient(client)) return null;
        Log("Device set to HSSP mode.");
        SetStatus("Measuring clock offset…");
        if (!await EstimateClockOffsetAsync(client)) return null;
        await ReadAndAdoptDeviceControlsAsync(client);
        if (IsCurrentHandyClient(client)) await EnsureCurrentScriptInstalledAsync(client);
        return null;
    }

    internal async Task<FirmwareGateState> ReadFirmwareGateAsync(HandyApiClient client)
    {
        await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
        try
        {
            if (!IsCurrentHandyClient(client)) return FirmwareGateState.Unknown;
            var info = await client.GetInfoAsync(LifetimeCts.Token);
            if (!IsCurrentHandyClient(client)) return FirmwareGateState.Unknown;
            var model = FormatDeviceDiagnosticValue(info.ModelName);
            Log($"Device hardware: model name {model}, model number {info.ModelNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not reported"}, model variant {info.ModelVariant?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not reported"}.");
            var state = GetFirmwareGateState(info.FirmwareVersion, info.FirmwareStatus);
            var supported = state == FirmwareGateState.Supported;
            var stateText = state switch
            {
                FirmwareGateState.UnsupportedVersion => "unsupported firmware",
                FirmwareGateState.UpdateRequired => "firmware update required",
                FirmwareGateState.Unknown => "firmware unknown",
                _ => "applied",
            };
            if (!CommitDeviceState(client, () =>
            {
                DeviceControlsSupported = supported;
                if (!supported)
                {
                    _controlsAvailable = _strokeAvailable = false;
                    _offsetHealth = _strokeHealth = state switch
                    {
                        FirmwareGateState.UnsupportedVersion => HandySyncValueHealth.UnsupportedFirmware,
                        FirmwareGateState.UpdateRequired => HandySyncValueHealth.FirmwareUpdateRequired,
                        _ => HandySyncValueHealth.FirmwareUnknown
                    };
                }
            })) return FirmwareGateState.Unknown;
            Log(supported
                ? $"Device firmware supported: {FormatDeviceDiagnosticValue(info.FirmwareVersion)}, status {info.FirmwareStatus}."
                : $"Device controls unavailable: firmware {FormatDeviceDiagnosticValue(info.FirmwareVersion)}, status {info.FirmwareStatus} ({stateText}).");
            return state;
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
        {
            if (!CommitDeviceState(client, () =>
            {
                DeviceControlsSupported = false;
                _controlsAvailable = _strokeAvailable = false;
                _offsetHealth = _strokeHealth = HandySyncValueHealth.FirmwareUnknown;
            })) return FirmwareGateState.Unknown;
            Log($"Could not verify device firmware; device controls are disabled: {ex.Message}");
            if (ex is HandyApiTimeoutException) throw;
            return FirmwareGateState.Unknown;
        }
        finally { ReleaseDeviceCommandGate(client); }
    }

    public async Task<bool> EstimateClockOffsetAsync(HandyApiClient client)
    {
        await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
        try
        {
            if (!IsCurrentHandyClient(client)) return false;
            var offset = await client.EstimateClockOffsetMsAsync(samples: 15, LifetimeCts.Token);
            if (!IsCurrentHandyClient(client)) return false;
            ClockOffsetMs = offset;
            Log($"Estimated client-server clock offset: {ClockOffsetMs} ms.");
            return true;
        }
        finally { ReleaseDeviceCommandGate(client); }
    }

    public Task EnsureCurrentScriptInstalledAsync(HandyApiClient client, CancellationToken cancellationToken = default) =>
        _scripts.EnsureInstalledAsync(client, cancellationToken);

    public string ReportConnectionFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is OperationCanceledException && LifetimeCts.IsCancellationRequested)
            return "Connection canceled";

        var status = exception is HandyApiTimeoutException && exception.Message.StartsWith("info:", StringComparison.Ordinal)
            ? "Firmware unverified; Handy disconnected"
            : "Handy error; see log";
        SetStatus(status);
        Log($"Handy error: {exception.Message}");
        return status;
    }

    internal enum FirmwareGateState
    {
        Supported,
        UnsupportedVersion,
        UpdateRequired,
        Unknown
    }

    internal static bool IsDeviceControlsFirmwareSupported(string? firmwareVersion, int? firmwareStatus) =>
        GetFirmwareGateState(firmwareVersion, firmwareStatus) == FirmwareGateState.Supported;

    private static FirmwareGateState GetFirmwareGateState(string? firmwareVersion, int? firmwareStatus)
    {
        if (string.IsNullOrWhiteSpace(firmwareVersion) || firmwareStatus is not (0 or 1 or 2))
            return FirmwareGateState.Unknown;

        var versionText = firmwareVersion.Split('+', 2)[0];
        if (!Version.TryParse(versionText, out var version)) return FirmwareGateState.Unknown;
        if (version.Major < 4) return FirmwareGateState.UnsupportedVersion;
        return firmwareStatus == 2 ? FirmwareGateState.UpdateRequired : FirmwareGateState.Supported;
    }

    private static string FormatDeviceDiagnosticValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "not reported";
        const int maxLength = 80;
        var bounded = value.Length <= maxLength ? value : value[..maxLength] + "…";
        return System.Text.Json.JsonSerializer.Serialize(bounded);
    }

    public IHandySyncViewRegistration AttachView(IHandySyncSessionView view, bool visible = true) => _dispatcher.Invoke(() =>
    {
        ArgumentNullException.ThrowIfNull(view);
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        var existing = _views.Find(item => ReferenceEquals(item.View, view));
        if (existing is not null) return existing;
        var registration = new ViewRegistration(this, view, visible);
        _views.Add(registration);
        QueueSnapshot(registration, State.Current);
        return (IHandySyncViewRegistration)registration;
    });

    private void RemoveRegistration(ViewRegistration registration) => _dispatcher.Invoke(() =>
    {
        registration.Active = false;
        registration.ClearAdjustments();
        _views.Remove(registration);
    });

    private void UpdateRegistration(ViewRegistration registration, Action update) => _dispatcher.Invoke(() =>
    {
        if (_disposed == 0 && registration.Active) update();
    });

    // Only called inside a state commit: input cannot change between this decision and adoption.
    private bool IsAdjusting(HandySyncSlider slider) => _views.Any(registration => registration.Active && registration.Visible
        && (slider == HandySyncSlider.Offset ? registration.OffsetAdjusting : registration.StrokeAdjusting));

    private void QueueSnapshot(ViewRegistration registration, HandySyncSessionViewState state) =>
        _dispatcher.Notify(() => _dispatcher.Invoke(() =>
        {
            if (!registration.Active || _disposed != 0 || state.Revision <= registration.DeliveredRevision) return;
            registration.DeliveredRevision = state.Revision;
            registration.View.OnSessionStateChanged(state);
        }));

    private void OnStateChanged(HandySyncSessionViewState state)
    {
        foreach (var registration in _views.ToArray()) QueueSnapshot(registration, state);
    }

    private bool CommitPlaybackState(MpvSession session, Action change) => _dispatcher.Invoke(() =>
    {
        if (_disposed != 0 || IsClosing || !ReferenceEquals(Mpv, session)) return false;
        change();
        PublishViewStateCore();
        return true;
    });

    public void OnMpvDurationChanged(MpvSession session, double seconds) =>
        CommitPlaybackState(session, () => _playbackDurationSeconds = seconds);

    public void OnMpvDisconnected(MpvSession session) => _dispatcher.Post(() =>
    {
        if (_disposed == 0 && !IsClosing && ReferenceEquals(Mpv, session)) _ = DetachMpvAsync();
    });

    public HandyApiClient? Handy { get; private set; }
    public long HandyGeneration { get; private set; }
    private MpvSession? _mpv;
    private double _playbackPositionSeconds;
    private double _playbackDurationSeconds;
    public MpvSession? Mpv { get => Volatile.Read(ref _mpv); set => CommitState(() =>
    {
        if (ReferenceEquals(_mpv, value)) return;
        _mpv = value;
        _playbackPositionSeconds = value?.PositionSeconds ?? 0;
        _playbackDurationSeconds = value?.DurationSeconds ?? 0;
    }); }
    private bool _mpvAttachInProgress;
    private bool _mpvDetaching;
    private bool _videoTransportPending;
    private string? _playbackFailureStatus;
    private long _playbackCommandGeneration;
    private long _playbackTransitionGeneration;
    private bool _isClosing;
    public bool IsClosing { get => _isClosing; set => CommitState(() => _isClosing = value); }
    public bool AllowClose { get; private set; }
    private bool _handyDisconnecting;
    public bool HandyDisconnecting { get => _handyDisconnecting; set => CommitState(() => _handyDisconnecting = value); }

    public void ReplaceHandyClient(HandyApiClient? client) => CommitState(() =>
    {
        if (ReferenceEquals(Handy, client)) return;
        Handy = client;
        if (client is not null) _disconnectCompletionStatus = null;
        _ready = false;
        _devicePrepared = false;
        HandyGeneration++;
        PollFailureCounts.Clear();
        _offsetPollRecoveryPending = false;
        _strokePollRecoveryPending = false;
        ResetDevicePresentation();
    });

    public bool IsCurrentHandyClient(HandyApiClient? client) =>
        client is not null && ReferenceEquals(Handy, client) && !HandyDisconnecting && !IsClosing;

    public DisconnectPreparation BeginDisconnect()
    {
        CancellationTokenSource? offset = null;
        CancellationTokenSource? stroke = null;
        var started = false;
        var preparation = _dispatcher.Invoke(() =>
        {
            if (HandyDisconnecting) return new DisconnectPreparation(null, false);
            started = true;
            _handyDisconnecting = true;
            _disconnectPending = false;
            _ready = false;
            _devicePrepared = false;
            _status = _disconnectCompletionStatus ?? "Disconnecting Handy…";
            _controlsAvailable = _strokeAvailable = true;
            offset = OffsetWriteCts;
            stroke = StrokeWriteCts;
            OffsetWriteCts = StrokeWriteCts = null;
            PollFailureCounts.Clear();
            StrokeMinAbsolute = StrokeMaxAbsolute = null;
            TemperatureHighTrigger = TemperatureHysteresis = null;
            TemperatureBand = DeviceTemperatureBand.Normal;
            var client = Handy;
            var shouldStop = ShouldStopDeviceOnDisconnect(InstalledScriptClient, client);
            ReplaceHandyClient(null);
            _installedScriptClient = null;
            _installedScriptVersion = -1;
            PublishViewStateCore();
            return new DisconnectPreparation(client, shouldStop);
        });
        if (started)
        {
            // Cancellation/transport callbacks are outside the short state commit.
            DevicePollTimer.Stop();
            offset?.Cancel();
            stroke?.Cancel();
            preparation.Client?.CancelPendingRequests();
        }
        return preparation;
    }

    private Task<bool>? _disconnectTask;

    internal Task<bool> DisconnectDeviceAsync(Action<Exception> reportFailure, TimeSpan drainTimeout, TimeSpan stopTimeout)
    {
        if (_disconnectTask is { IsCompleted: false }) return _disconnectTask;
        if (HandyDisconnecting) return Task.FromResult(false);
        return _disconnectTask = DisconnectDeviceCoreAsync(reportFailure, drainTimeout, stopTimeout);
    }

    private async Task<bool> DisconnectDeviceCoreAsync(Action<Exception> reportFailure, TimeSpan drainTimeout, TimeSpan stopTimeout)
    {
        var disconnect = BeginDisconnect();
        var drain = await DrainDisconnectAsync(drainTimeout);
        if (drain.TimedOut)
        {
            SetDisconnectPending();
            _ = StopDisposeAndReleaseAsync(reportFailure, drain.GateWait, disconnect.Client, disconnect.ShouldStopDevice, stopTimeout);
            Log("Disconnect drain exceeded its time budget; retaining the client until in-flight work releases the command gate.");
            return false;
        }
        return await StopDisposeAndReleaseAsync(reportFailure, drain.GateWait, disconnect.Client, disconnect.ShouldStopDevice, stopTimeout);
    }

    public static bool ShouldStopDeviceOnDisconnect(HandyApiClient? installedClient, HandyApiClient? disconnectingClient) =>
        disconnectingClient is not null && ReferenceEquals(installedClient, disconnectingClient);

    public async Task<DisconnectDrainResult> DrainDisconnectAsync(TimeSpan timeout)
    {
        var gateWait = DeviceCommandGate.WaitAsync();
        try
        {
            await gateWait.WaitAsync(timeout);
            return new(gateWait, false);
        }
        catch (TimeoutException)
        {
            return new(gateWait, true);
        }
    }

    public async Task<bool> StopDisposeAndReleaseAsync(
        Action<Exception> reportFailure,
        Task gateWait,
        HandyApiClient? client,
        bool shouldStopDevice,
        TimeSpan stopTimeout)
    {
        await gateWait.ConfigureAwait(false);
        if (client is null)
        {
            DeviceCommandGate.Release();
            CompleteDisconnect();
            return true;
        }

        lock (_teardownGate)
        {
            if (!_teardownClients.Add(client))
            {
                DeviceCommandGate.Release();
                return true;
            }
        }

        var deferred = false;
        try
        {
            if (shouldStopDevice)
            {
                var stopTask = client.HsspStopForDisconnectAsync();
                try { await stopTask.WaitAsync(stopTimeout).ConfigureAwait(false); }
                catch (TimeoutException)
                {
                    SetDisconnectPending();
                    deferred = true;
                    _ = FinishDeferredTeardownAsync(reportFailure, stopTask, client);
                    reportFailure(new TimeoutException("Handy stop exceeded its disconnect time budget."));
                    return false;
                }
                catch (Exception ex)
                {
                    if (!client.PendingRequestsCompleted.IsCompleted)
                    {
                        SetDisconnectPending();
                        deferred = true;
                        _ = FinishDeferredTeardownAsync(reportFailure, Task.CompletedTask, client);
                    }
                    reportFailure(ex);
                    if (deferred) return false;
                }
            }
            if (!client.PendingRequestsCompleted.IsCompleted)
            {
                SetDisconnectPending();
                deferred = true;
                _ = FinishDeferredTeardownAsync(reportFailure, Task.CompletedTask, client);
                return false;
            }
            return true;
        }
        finally
        {
            // Reporting callbacks do not own disposal or completion publication.
            if (!deferred) DisposeAndCompleteDisconnect(reportFailure, client);
        }
    }

    private async Task FinishDeferredTeardownAsync(Action<Exception> reportFailure, Task stopTask, HandyApiClient client)
    {
        try { await stopTask.ConfigureAwait(false); }
        catch (Exception ex) { reportFailure(ex); }
        finally
        {
            await client.PendingRequestsCompleted.ConfigureAwait(false);
            DisposeAndCompleteDisconnect(reportFailure, client);
        }
    }

    private void DisposeAndCompleteDisconnect(Action<Exception> reportFailure, HandyApiClient client)
    {
        try { DisposeDisconnectedClient(reportFailure, client); }
        finally { CompleteDisconnect(); }
    }

    private void CompleteDisconnect() => CommitState(() =>
    {
        _handyDisconnecting = false;
        _disconnectPending = false;
        _ready = false;
        _devicePrepared = false;
        _status = _disconnectCompletionStatus ?? (Mpv is null ? "Idle" : "Playing (no Handy)");
        _disconnectCompletionStatus = null;
    });

    private void DisposeDisconnectedClient(Action<Exception> reportFailure, HandyApiClient client)
    {
        try { client.Dispose(); }
        catch (Exception ex) { reportFailure(ex); }
        finally { DeviceCommandGate.Release(); }
    }

    public async Task AttachMpvAsync(string mpvPipe)
    {
        if (IsClosing || Mpv is not null || _mpvAttachInProgress || _mpvDetaching) return;
        if (SelectedScript is null)
        {
            Log("Cannot attach to mpv: load a funscript first.");
            SetStatus("Funscript required");
            return;
        }

        mpvPipe = mpvPipe?.Trim() ?? "";
        if (mpvPipe.Length == 0)
        {
            Log("Could not attach to mpv; check that it is running and the configured IPC pipe is available.");
            SetStatus("mpv attach failed; see log");
            return;
        }

        var transition = _dispatcher.Invoke(() =>
        {
            if (IsClosing || Mpv is not null || _mpvAttachInProgress || _mpvDetaching) return 0L;
            _mpvAttachInProgress = true;
            var generation = Interlocked.Increment(ref _playbackTransitionGeneration);
            PublishViewStateCore();
            return generation;
        });
        if (transition == 0) return;

        var attachFailed = false;
        await SessionTransitionGate.WaitAsync();
        try
        {
            if (IsClosing || LifetimeCts.IsCancellationRequested
                || transition != Volatile.Read(ref _playbackTransitionGeneration)) return;
            SetStatus("Attaching to mpv video…");
            var session = new MpvSession();
            Mpv = session;
            _lastKnownPosition = session.PositionSeconds;
            _sincePositionUpdate.Restart();
            session.PauseChanged += ignored => _ = HandleMpvPauseChangedAsync(session);
            session.PositionChanged += seconds => _ = HandleMpvPositionChangedAsync(session, seconds);
            session.DurationChanged += seconds => OnMpvDurationChanged(session, seconds);
            session.SpeedChanged += ignored => { _ = HandleMpvSpeedChangedAsync(session); };
            session.Disconnected += () => OnMpvDisconnected(session);
            await session.AttachAsync(mpvPipe, LifetimeCts.Token);
            if (IsClosing || transition != Volatile.Read(ref _playbackTransitionGeneration)) return;
            CommitState(() =>
            {
                _attached = true;
                _status = session.IsPaused ? "Video attached (paused)" : PlaybackReady ? "Playing" : "Video playing (Handy not ready)";
            });
            Log("Attached to mpv IPC pipe.");
            SyncTimer.Start();

            if (PlaybackReady && !session.IsPaused)
                await HandleMpvPauseChangedAsync(session);
        }
        catch (Exception ex) when (ex is IOException or TaskCanceledException or ArgumentException)
        {
            if (IsClosing) return;
            Log("Could not attach to mpv; check that it is running and the configured IPC pipe is available.");
            attachFailed = true;
            Mpv?.Dispose();
            Mpv = null;
            SetAttachmentObserved(false);
        }
        finally
        {
            SessionTransitionGate.Release();
            CommitState(() => _mpvAttachInProgress = false);

        }
        if (attachFailed) SetStatus("mpv attach failed; see log");
    }

    public async Task HandleMpvPositionChangedAsync(MpvSession session, double position)
    {
        if (!CommitPlaybackState(session, () => _playbackPositionSeconds = position)) return;
        var expected = _lastKnownPosition + (session.IsPaused ? 0 : _sincePositionUpdate.Elapsed.TotalSeconds * (session.Speed ?? 1.0));
        var isSeek = Math.Abs(position - expected) > 0.75;
        _lastKnownPosition = position;
        _sincePositionUpdate.Restart();
        var client = Handy;
        if (!PlaybackReady || client is null || session.Speed != 1.0 || !isSeek || session.IsPaused) return;
        var scriptVersion = ScriptVersion;
        var generation = Interlocked.Increment(ref _playbackCommandGeneration);
        try
        {
            await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
            try
            {
                if (!IsCurrentPlaybackContext(session, client, scriptVersion)
                    || session.IsPaused || session.Speed != 1.0) return;
                await client.HsspPlayAsync(DeviceTimeMs(position), EstimatedServerTimeMs(), ct: LifetimeCts.Token);
            }
            finally { ReleaseDeviceCommandGate(client); }
            if (IsCurrentPlaybackContext(session, client, scriptVersion)) Log($"Seek detected, resynced at {position:F1}s.");
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        { ReportPlaybackFailure(session, client, "Resync failed", ex, generation, scriptVersion); }
    }

    public Task HandleMpvSpeedChangedAsync(MpvSession session) =>
        HandleMpvPauseChangedAsync(session);

    internal async Task SynchronizePlaybackAsync()
    {
        var client = Handy;
        var session = Mpv;
        if (!PlaybackReady || client is null || session is not { IsPaused: false, Speed: 1.0 }) return;
        var scriptVersion = ScriptVersion;
        var generation = Interlocked.Increment(ref _playbackCommandGeneration);
        try
        {
            await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
            try
            {
                if (!IsCurrentPlaybackContext(session, client, scriptVersion)
                    || session.IsPaused || session.Speed != 1.0) return;
                await client.HsspSyncTimeAsync(DeviceTimeMs(session.PositionSeconds), EstimatedServerTimeMs(), ct: LifetimeCts.Token);
            }
            finally { ReleaseDeviceCommandGate(client); }
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        { ReportPlaybackFailure(session, client, "Synchronization failed", ex, generation, scriptVersion); }
    }

    private readonly Stopwatch _sincePositionUpdate = Stopwatch.StartNew();
    private double _lastKnownPosition;

    internal bool ReportPlaybackFailure(MpvSession session, HandyApiClient client, string prefix, Exception error, long generation,
        long? scriptVersion = null)
    {
        var reported = CommitScriptState(() =>
        {
            if (!IsCurrentPlaybackContext(session, client) || generation != Volatile.Read(ref _playbackCommandGeneration)
                || scriptVersion is { } version && version != ScriptVersion) return false;
            if (error is HandyApiRequestCanceledException { IsLifecycleCancellation: true }
                || (LifetimeCts.IsCancellationRequested && error is OperationCanceledException and not HandyApiTimeoutException))
                return false;
            _ready = false;
            _status = error is HandyApiTimeoutException ? "Handy request timed out; device state is unknown"
                : error is HandyApiRequestCanceledException ? "Handy command canceled; device state is unknown"
                : "Handy command failed; device state is unknown";
            return true;
        });
        if (!reported) return false;
        SyncTimer.Stop();
        Log($"{prefix}: {error.Message}");
        return true;
    }
    public async Task SetVideoPausedAsync(bool paused)
    {
        var session = _dispatcher.Invoke(() =>
        {
            var current = Mpv;
            if (IsClosing || _mpvAttachInProgress || _mpvDetaching || current is null || current.IsPaused == paused || _videoTransportPending) return null;
            _videoTransportPending = true;
            PublishViewStateCore();
            return current;
        });
        if (session is null) return;

        try
        {
            await session.SetPauseAsync(paused, LifetimeCts.Token);
            var wait = Stopwatch.StartNew();
            while (ReferenceEquals(Mpv, session) && session.IsPaused != paused && wait.Elapsed < TimeSpan.FromSeconds(2))
                await Task.Delay(25, LifetimeCts.Token);
            if (ReferenceEquals(Mpv, session) && session.IsPaused != paused)
                Log($"mpv did not confirm video {(paused ? "pause" : "play")}.");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TaskCanceledException)
        {
            if (IsClosing || !ReferenceEquals(Mpv, session)) return;
            var action = paused ? "pause" : "play";
            Log($"Could not {action} mpv video; the player may have disconnected.");
            _playbackFailureStatus = $"mpv {action} failed; player state may be unknown";
            SetStatus(_playbackFailureStatus);
        }
        finally
        {
            CommitState(() => _videoTransportPending = false);
        }
    }

    internal async Task HandleMpvPauseChangedAsync(MpvSession session,
        HandyApiClient? expectedClient = null, long? expectedScriptVersion = null)
    {
        if (IsClosing || !ReferenceEquals(Mpv, session)) return;
        var scriptVersion = expectedScriptVersion ?? ScriptVersion;
        if (scriptVersion != ScriptVersion || expectedClient is not null && !ReferenceEquals(Handy, expectedClient)) return;
        PublishViewState();

        var client = expectedClient ?? Handy;
        if (!PlaybackReady || client is null)
        {
            SetStatus(session.IsPaused ? "Video paused (Handy not ready)" : "Video playing (Handy not ready)");
            return;
        }
        bool IsCurrentCommand() => IsCurrentPlaybackContext(session, client, scriptVersion);
        var generation = Interlocked.Increment(ref _playbackCommandGeneration);
        try
        {
            await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
            try
            {
                if (!IsCurrentCommand()) return;
                if (session.Speed != 1.0)
                {
                    await client.HsspStopAsync(LifetimeCts.Token);
                    if (!IsCurrentCommand()) return;
                    SetStatus("Sync suspended: requires 1x playback");
                    Log("Device synchronization suspended: mpv playback speed must be confirmed at 1x. Restore 1x to resume.");
                }
                else if (session.IsPaused)
                {
                    await client.HsspStopAsync(LifetimeCts.Token);
                    if (!IsCurrentCommand()) return;
                    SetStatus("Paused");
                    Log("Playback paused; device stopped.");
                }
                else
                {
                    await client.HsspPlayAsync(DeviceTimeMs(session.PositionSeconds), EstimatedServerTimeMs(), ct: LifetimeCts.Token);
                    if (!IsCurrentCommand()) return;
                    SetStatus("Playing");
                    Log("Playback resumed; device started.");
                }
            }
            finally { ReleaseDeviceCommandGate(client); }
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            if (ReportPlaybackFailure(session, client, "Play/stop failed", ex, generation, scriptVersion)
                && ex is not HandyApiTimeoutException && session.Speed != 1.0)
                SetStatus("Device stop failed: pause mpv and disconnect Handy");
        }
    }

    internal bool IsCurrentPlaybackContext(MpvSession session, HandyApiClient client, long? scriptVersion = null) =>
        ReferenceEquals(Mpv, session) && PlaybackReady && ReferenceEquals(Handy, client)
        && (scriptVersion is null || scriptVersion == ScriptVersion);
    public async Task DetachMpvAsync()
    {
        var admitted = _dispatcher.Invoke(() =>
        {
            if (IsClosing || _mpvDetaching) return false;
            Interlocked.Increment(ref _playbackTransitionGeneration);
            _mpvDetaching = true;
            PublishViewStateCore();
            return true;
        });
        if (!admitted) return;
        await SessionTransitionGate.WaitAsync();
        try
        {
            if (IsClosing || LifetimeCts.IsCancellationRequested) return;
            SyncTimer.Stop();
            var session = Mpv;
            var client = Handy;
            SetPlaybackReady(false);
            SetAttachmentObserved(false);
            Mpv = null;
            session?.Dispose();


            if (client is not null)
            {
                try { await StopPlaybackDeviceAsync(client); }
                catch (OperationCanceledException) when (IsClosing) { return; }
                catch (Exception ex) { Log($"Could not stop Handy playback: {ex.Message}"); }
                if (IsClosing) return;
                try { await EnsureCurrentScriptInstalledAsync(client); }
                catch (Exception ex) when (ex is HandyApiException or IOException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
                {
                    if (ReferenceEquals(Handy, client)) Log($"Could not install the selected script after stopping: {ex.Message}");
                }
            }

            if (!IsClosing)
            {
                CommitScriptState(() =>
                {
                    // A retained restoration belongs to its original client, not a later connection.
                    if (IsClosing || !ReferenceEquals(Handy, client)) return false;
                    _ready = client is not null && SelectedScript is not null
                        && ReferenceEquals(_installedScriptClient, client)
                        && _installedScriptVersion == ScriptVersion;
                    _status = _playbackFailureStatus ?? (PlaybackReady ? "Handy ready" : "Idle");
                    _playbackFailureStatus = null;
                    return true;
                });
            }
        }
        finally
        {
            SessionTransitionGate.Release();
            CommitState(() => _mpvDetaching = false);
        }
    }

    private enum CloseAdmission { Accepted, AlreadyRequested, Complete }

    public async Task<HandySyncCloseResult> RequestCloseAsync(HandySyncUiPreferences preferences,
        string connectionKey, string mpvPipe)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var admitted = _dispatcher.Invoke(() =>
        {
            if (AllowClose) return CloseAdmission.Complete;
            if (_disposed != 0 || IsClosing || _closeAttemptInProgress) return CloseAdmission.AlreadyRequested;
            _closeAttemptInProgress = true;
            _isClosing = true;
            PublishViewStateCore();
            return CloseAdmission.Accepted;
        });
        if (admitted == CloseAdmission.Complete) return new(true);
        if (admitted == CloseAdmission.AlreadyRequested) return new(false, AlreadyRequested: true);
        try
        {
            try
            {
                _settingsPersistence.Prepare(State.Current, preferences, connectionKey, mpvPipe);
                if (_settingsCanBeSaved) _settingsPersistence.Save();
                else Log("Settings were not saved because the existing settings could not be loaded.");
            }
            catch (SettingsException error)
            {
                CommitState(() =>
                {
                    _isClosing = false;
                    _status = "Settings not saved; see log";
                });
                return new(false, $"Settings not saved: {error.Message}");
            }

            try { await ShutdownAsync(); }
            catch (Exception)
            {
                // Cleanup failure still permits the final window close, as the form workflow did.
                try { Log("Session shutdown cleanup failed; closing the application."); }
                catch (Exception) { /* Diagnostic failure cannot withhold final close admission. */ }
            }
            finally { _dispatcher.Invoke(() => AllowClose = true); }
            return new(true);
        }
        finally { _dispatcher.Invoke(() => _closeAttemptInProgress = false); }
    }

    private Task ShutdownAsync()
    {
        lock (_shutdownGate)
        {
            if (_shutdownTask is not null) return _shutdownTask;
            _shutdownTask = ShutdownCoreAsync();
            return _shutdownTask;
        }
    }

    private async Task ShutdownCoreAsync()
    {
        IsClosing = true;
        SyncTimer.Stop();
        DevicePollTimer.Stop();
        OffsetWriteCts?.Cancel();
        StrokeWriteCts?.Cancel();
        // Cancel lifecycle-aware playback work before waiting for the
        // transition gate, so queued detach/transport operations can unwind.
        LifetimeCts.Cancel();
        var timedOut = false;
        var transitionAcquired = false;
        try
        {
            transitionAcquired = await SessionTransitionGate.WaitAsync(TimeSpan.FromSeconds(2));
            if (!transitionAcquired)
            {
                timedOut = true;
                Log("Shutdown is waiting for in-flight session work to finish.");
            }
            else
            {
                var session = Mpv;
                Mpv = null;
                SetPlaybackReady(false);
                SetAttachmentObserved(false);
                session?.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log($"Shutdown cleanup failed: {ex.Message}");
        }
        finally
        {
            if (transitionAcquired) SessionTransitionGate.Release();
        }

        var disconnected = await DisconnectDeviceAsync(ReportDeviceStopFailure,
            timedOut ? TimeSpan.Zero : _disconnectDrainTimeout, TimeSpan.FromSeconds(2));
        if (!disconnected) Log("Shutdown is waiting for in-flight session work to finish.");

    }
    public async Task<bool> ConnectHandyAsync(string connectionKey)
    {
        var admitted = _dispatcher.Invoke(() =>
        {
            if (IsClosing || HandyDisconnecting || _isConnecting || Handy is not null) return false;
            _isConnecting = true;
            PublishViewStateCore();
            return true;
        });
        if (!admitted) return false;
        try
        {
            connectionKey = connectionKey?.Trim() ?? "";
            return ValidateConnectionKey(connectionKey) && await _connection.ConnectAsync(connectionKey);
        }
        finally { CommitState(() => _isConnecting = false); }
    }
    public Task ToggleVideoPausedAsync() => Mpv is { } session
        ? SetVideoPausedAsync(!session.IsPaused) : Task.CompletedTask;

    public async Task SeekVideoAbsoluteAsync(double seconds)
    {
        var session = Mpv;
        if (IsClosing || _mpvAttachInProgress || _mpvDetaching || _videoTransportPending || session is null) return;
        try { await session.SeekAsync(seconds, LifetimeCts.Token); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TaskCanceledException)
        {
            if (!IsClosing && ReferenceEquals(Mpv, session))
                Log("Could not seek mpv video; check that the player is still attached.");
        }
    }

    private long EstimatedServerTimeMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + ClockOffsetMs;
    private static long DeviceTimeMs(double positionSeconds) => (long)(positionSeconds * 1000);

    private async Task StopPlaybackDeviceAsync(HandyApiClient client)
    {
        await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
        try
        {
            if (ReferenceEquals(Handy, client))
                await client.HsspStopAsync(CancellationToken.None);
        }
        finally { ReleaseDeviceCommandGate(client); }
    }

    public async Task SeekVideoRelativeAsync(double seconds)
    {
        var session = Mpv;
        if (IsClosing || _mpvAttachInProgress || _mpvDetaching || _videoTransportPending || session is null) return;
        try { await session.SeekRelativeAsync(seconds, LifetimeCts.Token); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TaskCanceledException)
        {
            if (!IsClosing && ReferenceEquals(Mpv, session))
                Log("Could not seek mpv video; check that the player is still attached.");
        }
    }

    public Task DisconnectHandyAsync() =>
        DisconnectDeviceAsync(ReportDeviceStopFailure, _disconnectDrainTimeout, TimeSpan.FromSeconds(2));
    public void SetOffset(int milliseconds)
    {
        var write = _dispatcher.Invoke(() =>
        {
            if (IsClosing || HandyDisconnecting || !_controlsAvailable) return (Client: (HandyApiClient?)null, Cancellation: (CancellationTokenSource?)null);

            OffsetEditVersion++;
            OffsetWriteFailed = false;
            var client = Handy;
            CancellationTokenSource? write = null;
            if (client is not null && IsCurrentHandyClient(client) && DeviceControlsSupported)
            {
                OffsetWriteCts?.Cancel();
                write = CancellationTokenSource.CreateLinkedTokenSource(LifetimeCts.Token);
                OffsetWriteCts = write;
            }
            else
            {
                OffsetWriteCts?.Cancel();
                OffsetWriteCts = null;
            }
            AcceptOffset(milliseconds, write is null ? HandySyncValueHealth.Offline : HandySyncValueHealth.Pending);
            PublishViewStateCore();
            return (Client: write is null ? null : client, Cancellation: write);
        });
        if (write.Client is not null && write.Cancellation is not null)
        {
            if (_dispatcher.Invoke(() => ReferenceEquals(OffsetWriteCts, write.Cancellation)))
                _ = WriteOffsetAfterDebounceAsync(write.Client, milliseconds, write.Cancellation);
            else
                write.Cancellation.Dispose();
        }
    }
    public void SetStrokeRange(int minimumPercent, int maximumPercent)
    {
        var write = _dispatcher.Invoke(() =>
        {
            if (IsClosing || HandyDisconnecting || !_strokeAvailable) return (Client: (HandyApiClient?)null, Cancellation: (CancellationTokenSource?)null);

            StrokeEditVersion++;
            StrokeWriteFailed = false;
            StrokeMinAbsolute = null;
            StrokeMaxAbsolute = null;
            var client = Handy;
            CancellationTokenSource? cancellation = null;
            if (client is not null && IsCurrentHandyClient(client) && DeviceControlsSupported && HasDeviceSlider)
            {
                StrokeWriteCts?.Cancel();
                cancellation = CancellationTokenSource.CreateLinkedTokenSource(LifetimeCts.Token);
                StrokeWriteCts = cancellation;
            }
            else
            {
                StrokeWriteCts?.Cancel();
                StrokeWriteCts = null;
            }
            AcceptStroke(minimumPercent, maximumPercent, cancellation is null ? HandySyncValueHealth.Offline : HandySyncValueHealth.Pending);
            PublishViewStateCore();
            return (Client: cancellation is null ? null : client, Cancellation: cancellation);
        });
        if (write.Client is not null && write.Cancellation is not null)
        {
            if (_dispatcher.Invoke(() => ReferenceEquals(StrokeWriteCts, write.Cancellation)))
                _ = WriteStrokeAfterDebounceAsync(write.Client, minimumPercent, maximumPercent, write.Cancellation);
            else
                write.Cancellation.Dispose();
        }
    }

    private async Task WriteOffsetAfterDebounceAsync(HandyApiClient client, int offset, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            await Task.Delay(200, token);
            await DeviceCommandGate.WaitAsync(token);
            try
            {
                if (token.IsCancellationRequested || !DeviceControlsSupported || HandyDisconnecting
                    || !ReferenceEquals(Handy, client) || !ReferenceEquals(OffsetWriteCts, cancellation)) return;
                OffsetWriteInFlight = true;
                await client.SetOffsetAsync(offset, token);
                if (token.IsCancellationRequested || !ReferenceEquals(OffsetWriteCts, cancellation)) return;
                if (CommitDeviceState(client, () =>
                {
                    OffsetWriteFailed = false;
                    OffsetInitialReadFailed = false;
                    LastDeviceOffset = offset;
                    _offsetPollRecoveryPending = false;
                    AcceptOffset(offset, HandySyncValueHealth.Applied);
                }, () => !token.IsCancellationRequested && ReferenceEquals(OffsetWriteCts, cancellation)))
                    Log($"Device offset applied: {offset} ms.");
            }
            finally { OffsetWriteInFlight = false; ReleaseDeviceCommandGate(client); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (IsCurrentHandyClient(client) && !token.IsCancellationRequested && ReferenceEquals(OffsetWriteCts, cancellation))
            {
                if (CommitDeviceState(client, () =>
                {
                    OffsetWriteFailed = true;
                    _offsetHealth = HandySyncValueHealth.NotConfirmed;
                }, () => !token.IsCancellationRequested && ReferenceEquals(OffsetWriteCts, cancellation)))
                {
                    var failure = ex is HandyApiTimeoutException ? "timed out" : "failed";
                    Log($"Device offset write {failure}: {ex.Message}");
                }
            }
        }
        finally
        {
            if (ReferenceEquals(OffsetWriteCts, cancellation)) OffsetWriteCts = null;
            cancellation.Dispose();
        }
    }

    public async Task PollDeviceValuesAsync()
    {
        var client = _dispatcher.Invoke(() =>
        {
            if (DevicePollBusy || Handy is null || !DeviceControlsSupported || HandyDisconnecting || IsClosing) return null;
            DevicePollBusy = true;
            return Handy;
        });
        if (client is null) return;
        if (!await DeviceCommandGate.WaitAsync(0))
        {
            _dispatcher.Invoke(() => DevicePollBusy = false);
            return;
        }
        var offsetVersion = OffsetEditVersion;
        var strokeVersion = StrokeEditVersion;
        var endpoint = "hstp/offset";
        try
        {
            if (!IsCurrentPollClient(client)) return;
            var offset = await client.GetOffsetAsync(LifetimeCts.Token);
            if (!IsCurrentPollClient(client)) return;
            if (!CommitDeviceState(client, () =>
            {
                PollFailureCounts.Remove(endpoint);
                var mayApply = DeviceControlLogic.ShouldApplyPolledValue(offsetVersion, OffsetEditVersion,
                    OffsetWriteCts is not null || OffsetWriteFailed, OffsetWriteInFlight, IsAdjusting(HandySyncSlider.Offset));
                var canAdopt = mayApply && (!OffsetInitialReadFailed || offsetVersion == OffsetInitialReadEditVersion);
                if (canAdopt && LastDeviceOffset != offset)
                {
                    var changed = LastDeviceOffset is int previous && previous != offset;
                    OffsetInitialReadFailed = false;
                    LastDeviceOffset = offset;
                    _offsetPollRecoveryPending = false;
                    AcceptOffset(offset, changed ? HandySyncValueHealth.ChangedExternally : HandySyncValueHealth.Applied);
                }
                else if (_offsetPollRecoveryPending && LastDeviceOffset == offset && canAdopt)
                {
                    _offsetPollRecoveryPending = false;
                    SetOffsetHealth(HandySyncValueHealth.Applied);
                }
            }, () => IsCurrentPollClient(client))) return;

            if (HasDeviceSlider && IsCurrentPollClient(client))
            {
                endpoint = "slider/stroke";
                var stroke = await client.GetStrokeAsync(LifetimeCts.Token);
                if (!IsCurrentPollClient(client)) return;
                if (!CommitDeviceState(client, () =>
                {
                    PollFailureCounts.Remove(endpoint);
                    var mayApply = DeviceControlLogic.ShouldApplyPolledValue(strokeVersion, StrokeEditVersion,
                        StrokeWriteCts is not null || StrokeWriteFailed, StrokeWriteInFlight, IsAdjusting(HandySyncSlider.Stroke));
                    var canAdopt = mayApply && (!StrokeInitialReadFailed || strokeVersion == StrokeInitialReadEditVersion);
                    if (!canAdopt) return;
                    var changed = LastDeviceStroke is { } previous && (previous.Min != stroke.Min || previous.Max != stroke.Max);
                    var firstRead = LastDeviceStroke is null;
                    StrokeInitialReadFailed = false;
                    LastDeviceStroke = stroke;
                    var health = changed ? HandySyncValueHealth.ChangedExternally
                        : firstRead || _strokePollRecoveryPending ? HandySyncValueHealth.Applied : _strokeHealth;
                    _strokePollRecoveryPending = false;
                    AcceptDeviceStroke(stroke, health);
                }, () => IsCurrentPollClient(client))) return;
            }

            DevicePollTick++;
            if (HasDeviceSlider && DevicePollTick % 3 == 0 && IsCurrentPollClient(client))
            {
                endpoint = "slider/state";
                await UpdateTemperatureAsync(client);
                if (!IsCurrentPollClient(client)) return;
                PollFailureCounts.Remove(endpoint);
            }
        }
        catch (OperationCanceledException) when (LifetimeCts.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (!IsCurrentPollClient(client)) return;
            var failureCount = 0;
            if (!CommitDeviceState(client, () =>
            {
                failureCount = PollFailureCounts.GetValueOrDefault(endpoint) + 1;
                PollFailureCounts[endpoint] = failureCount;
                if (endpoint == "slider/state")
                {
                    TemperatureBand = DeviceTemperatureBand.Normal;
                    _motorTemperature = null;
                    _temperatureUnavailable = true;
                }
                if (failureCount >= 3)
                {
                    if (endpoint == "hstp/offset" && !OffsetWriteFailed)
                    {
                        _offsetPollRecoveryPending = true;
                        _offsetHealth = HandySyncValueHealth.Unknown;
                    }
                    if (endpoint == "slider/stroke" && !StrokeWriteFailed)
                    {
                        _strokePollRecoveryPending = true;
                        _strokeHealth = HandySyncValueHealth.Unknown;
                    }
                }
            }, () => IsCurrentPollClient(client))) return;
            if (failureCount == 1)
                Log($"Device value polling failed: {endpoint}: {ex.Message}");
        }
        finally
        {
            ReleaseDeviceCommandGate(client);
            _dispatcher.Invoke(() => DevicePollBusy = false);
        }
    }

    internal async Task UpdateTemperatureAsync(HandyApiClient client)
    {
        if (!IsCurrentPollClient(client)) return;
        var state = await client.GetSliderStateAsync(LifetimeCts.Token);
        if (!IsCurrentPollClient(client)) return;
        var previous = TemperatureBand;
        var trigger = TemperatureHighTrigger ?? 75;
        if (!CommitDeviceState(client, () =>
        {
            TemperatureBand = DeviceControlLogic.GetTemperatureBand(previous, state.MotorTemperature, trigger, TemperatureHysteresis ?? 10);
            _motorTemperature = state.MotorTemperature;
            _temperatureUnavailable = false;
        })) return;
        if (previous != TemperatureBand)
            Log($"Motor temperature state: {previous} -> {TemperatureBand} ({state.MotorTemperature:F1} °C, trigger {trigger:F1} °C).");
    }

    internal void ReleaseDeviceCommandGate(HandyApiClient client)
    {
        var drain = client.PendingRequestsCompleted;
        if (drain.IsCompleted)
            DeviceCommandGate.Release();
        else
            _ = drain.ContinueWith(_ => DeviceCommandGate.Release(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    internal async Task ReadAndAdoptDeviceControlsAsync(HandyApiClient client)
    {
        if (!DeviceControlsSupported) return;
        if (!SetControlAvailability(client, false, false)) return;
        var gateAcquired = false;
        try
        {
            await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
            gateAcquired = true;
            if (!ReferenceEquals(Handy, client) || HandyDisconnecting) return;

            try
            {
                var capabilities = await client.GetCapabilitiesAsync(LifetimeCts.Token);
                if (!IsCurrentHandyClient(client)) return;
                if (capabilities.SliderCount is < 0 or null)
                {
                    HasDeviceSlider = false;
                    SetStrokeHealth(HandySyncValueHealth.CapabilitiesUnavailable);
                    Log("Device slider capability is missing or invalid; stroke controls are disabled.");
                }
                else
                {
                    HasDeviceSlider = capabilities.SliderCount > 0;
                    if (!HasDeviceSlider)
                    {
                        SetStrokeHealth(HandySyncValueHealth.NoSlider);
                        Log("Device has no slider; stroke controls are disabled.");
                    }
                }
            }
            catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
            {
                if (!IsCurrentHandyClient(client)) return;
                if (ex is HandyApiTimeoutException) throw;
                HasDeviceSlider = false;
                SetStrokeHealth(HandySyncValueHealth.CapabilitiesUnavailable);
                Log($"Could not read device capabilities: {ex.Message}");
            }

            try
            {
                var settings = await client.GetSliderSettingsAsync(LifetimeCts.Token);
                if (!IsCurrentHandyClient(client)) return;
                SetSliderSettings(settings);
            }
            catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
            {
                if (!IsCurrentHandyClient(client)) return;
                if (ex is HandyApiTimeoutException) throw;
                SetSliderSettings(null);
                Log($"Could not read physical slider settings: {ex.Message}");
            }

            try
            {
                var currentOffset = await client.GetOffsetAsync(LifetimeCts.Token);
                if (!IsCurrentHandyClient(client)) return;
                if (!CommitDeviceState(client, () =>
                {
                    OffsetInitialReadFailed = false;
                    OffsetWriteFailed = false;
                    LastDeviceOffset = currentOffset;
                    _offsetPollRecoveryPending = false;
                    AcceptOffset(currentOffset, HandySyncValueHealth.Applied);
                })) return;
                Log($"Device HSTP offset on connect: {currentOffset} ms.");
            }
            catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
            {
                if (!IsCurrentHandyClient(client)) return;
                if (ex is HandyApiTimeoutException) throw;
                OffsetInitialReadFailed = true;
                OffsetInitialReadEditVersion = OffsetEditVersion;
                OffsetWriteFailed = false;
                SetOffsetHealth(HandySyncValueHealth.NotApplied);
                Log($"Could not read device offset: {ex.Message}");
            }

            if (HasDeviceSlider)
            {
                try
                {
                    var currentStroke = await client.GetStrokeAsync(LifetimeCts.Token);
                    if (!IsCurrentHandyClient(client)) return;
                    if (!CommitDeviceState(client, () =>
                    {
                        StrokeInitialReadFailed = false;
                        StrokeWriteFailed = false;
                        LastDeviceStroke = currentStroke;
                        _strokePollRecoveryPending = false;
                        AcceptDeviceStroke(currentStroke, HandySyncValueHealth.Applied);
                    })) return;
                    Log($"Device stroke on connect: {currentStroke.Min:P0}-{currentStroke.Max:P0} "
                        + $"({currentStroke.MinAbsolute:F1}-{currentStroke.MaxAbsolute:F1} mm).");
                }
                catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
                {
                    if (!IsCurrentHandyClient(client)) return;
                    if (ex is HandyApiTimeoutException) throw;
                    StrokeInitialReadFailed = true;
                    StrokeInitialReadEditVersion = StrokeEditVersion;
                    StrokeWriteFailed = false;
                    SetStrokeHealth(HandySyncValueHealth.NotApplied);
                    Log($"Could not read device stroke: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (LifetimeCts.IsCancellationRequested)
        {
        }
        finally
        {
            if (gateAcquired) ReleaseDeviceCommandGate(client);
        }

        if (DeviceControlsSupported && !HandyDisconnecting && !IsClosing && !LifetimeCts.IsCancellationRequested
            && SetControlAvailability(client, true, HasDeviceSlider))
        {
            DevicePollTimer.Start();
        }
    }

    private bool IsCurrentPollClient(HandyApiClient client) =>
        ReferenceEquals(Handy, client) && !HandyDisconnecting && !IsClosing && !LifetimeCts.IsCancellationRequested;

    private async Task WriteStrokeAfterDebounceAsync(HandyApiClient client, int minimum, int maximum, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            await Task.Delay(200, token);
            await DeviceCommandGate.WaitAsync(token);
            try
            {
                if (token.IsCancellationRequested || !DeviceControlsSupported || !HasDeviceSlider || HandyDisconnecting
                    || !ReferenceEquals(Handy, client) || !ReferenceEquals(StrokeWriteCts, cancellation)) return;
                StrokeWriteInFlight = true;
                var accepted = await client.SetStrokeAsync(DeviceControlLogic.ToRelativeStroke(minimum), DeviceControlLogic.ToRelativeStroke(maximum), token);
                if (token.IsCancellationRequested || !ReferenceEquals(StrokeWriteCts, cancellation)) return;
                if (CommitDeviceState(client, () =>
                {
                    StrokeWriteFailed = false;
                    StrokeInitialReadFailed = false;
                    LastDeviceStroke = accepted;
                    _strokePollRecoveryPending = false;
                    AcceptDeviceStroke(accepted, HandySyncValueHealth.Applied);
                }, () => !token.IsCancellationRequested && ReferenceEquals(StrokeWriteCts, cancellation)))
                    Log($"Device stroke applied: {accepted.Min:P0}-{accepted.Max:P0} ({accepted.MinAbsolute:F1}-{accepted.MaxAbsolute:F1} mm).");
            }
            finally { StrokeWriteInFlight = false; ReleaseDeviceCommandGate(client); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (IsCurrentHandyClient(client) && !token.IsCancellationRequested && ReferenceEquals(StrokeWriteCts, cancellation))
            {
                if (CommitDeviceState(client, () =>
                {
                    StrokeWriteFailed = true;
                    _strokeHealth = HandySyncValueHealth.NotConfirmed;
                }, () => !token.IsCancellationRequested && ReferenceEquals(StrokeWriteCts, cancellation)))
                {
                    var failure = ex is HandyApiTimeoutException ? "timed out" : "failed";
                    Log($"Device stroke write {failure}: {ex.Message}");
                }
            }
        }
        finally
        {
            if (ReferenceEquals(StrokeWriteCts, cancellation)) StrokeWriteCts = null;
            cancellation.Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _dispatcher.Invoke(() =>
        {
            State.Changed -= OnStateChanged;
            foreach (var registration in _views)
            {
                registration.Active = false;
                registration.ClearAdjustments();
            }
            _views.Clear();
        });
        if (_ownsDispatcher) _dispatcher.Dispose();
        SyncTimer.Dispose();
        DevicePollTimer.Dispose();
        IsClosing = true;
        // Writes are linked to the session lifetime and dispose their own sources.
        OffsetWriteCts = null;
        StrokeWriteCts = null;
        LifetimeCts.Cancel();
        // Deferred disconnect and detach can outlive the window. Their finally
        // blocks must be able to release their permits before disposal.
        DisposalCompleted = DisposeAfterOperationsAsync();
    }

    private async Task DisposeAfterOperationsAsync()
    {
        await SessionTransitionGate.WaitAsync().ConfigureAwait(false);
        await DeviceCommandGate.WaitAsync().ConfigureAwait(false);
        LifetimeCts.Dispose();
        DeviceCommandGate.Dispose();
        SessionTransitionGate.Dispose();
        var handy = Handy;
        Handy = null;
        handy?.Dispose();
        var mpv = Mpv;
        Mpv = null;
        mpv?.Dispose();
    }
}
