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
    private long _scriptVersion;
    public long ScriptVersion { get => _scriptVersion; set => CommitState(() => _scriptVersion = value); }
    private HandyApiClient? _installedScriptClient;
    public HandyApiClient? InstalledScriptClient { get => _installedScriptClient; set => CommitState(() => _installedScriptClient = value); }
    private long _installedScriptVersion = -1;
    public long InstalledScriptVersion { get => _installedScriptVersion; set => CommitState(() => _installedScriptVersion = value); }

    private readonly Func<Task<bool>> _connectHandy;
    private readonly Func<Task> _disconnectHandy;
    private readonly IHandySyncSessionDispatcher _dispatcher;
    private readonly bool _ownsDispatcher;
    private readonly List<ViewRegistration> _views = [];
    private sealed class ViewRegistration(IHandySyncSessionView view)
    {
        public IHandySyncSessionView View { get; } = view;
        public bool Active { get; set; } = true;
        public long DeliveredRevision { get; set; } = -1;
    }
    private readonly HashSet<HandyApiClient> _teardownClients = [];
    private readonly object _teardownGate = new();

    public HandySyncSessionController(
        IHandySyncSessionHost host,
        HandySyncSessionState state,
        Func<Task<bool>> connectHandy,
        Func<Task> disconnectHandy,
        IHandySyncSessionDispatcher? dispatcher = null)
    {
        _dispatcher = dispatcher ?? new HandySyncSessionDispatcher();
        _ownsDispatcher = dispatcher is null;
        Host = host ?? throw new ArgumentNullException(nameof(host));
        State = state ?? throw new ArgumentNullException(nameof(state));
        _connectHandy = connectHandy ?? throw new ArgumentNullException(nameof(connectHandy));
        _disconnectHandy = disconnectHandy ?? throw new ArgumentNullException(nameof(disconnectHandy));
        State.BindDispatcher(_dispatcher);
        State.Changed += OnStateChanged;
        PublishViewState();
    }

    public HandySyncSessionState State { get; }
    public IHandySyncSessionHost Host { get; }
    public Funscript? SelectedScript { get; private set; }
    public string SelectedScriptPath { get; private set; } = "";
    public string? DisconnectCompletionStatus { get; set; }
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
    public bool PlaybackReady => _ready && !IsClosing && !HandyDisconnecting && Handy is not null
        && SelectedScript is not null && ReferenceEquals(InstalledScriptClient, Handy) && InstalledScriptVersion == ScriptVersion;

    public void SelectScript(Funscript script, string path) => CommitState(() =>
    {
        ArgumentNullException.ThrowIfNull(script);
        SelectedScript = script;
        SelectedScriptPath = path;
        _scriptVersion++;
        _ready = false;
    });

    public void SetPlaybackReady(bool ready) => CommitState(() => _ready = ready);
    public void SetAttachmentObserved(bool attached) => CommitState(() => _attached = attached);
    public void CompleteDevicePreparation() => CommitState(() => { _devicePrepared = true; _ready = true; });
    public void SetControlAvailability(bool offset, bool stroke) => CommitState(() =>
    {
        _controlsAvailable = offset;
        _strokeAvailable = stroke;
    });
    public void AcceptOffset(int value) => CommitState(() => _offsetMilliseconds = Math.Clamp(value, -1000, 1000));
    public void AcceptStroke(int minimum, int maximum) => CommitState(() =>
    {
        (_strokeMinimumPercent, _strokeMaximumPercent) = DeviceControlLogic.NormalizeStrokeRange(minimum, maximum);
    });
    public void SetStatus(string status) => CommitState(() => _status = status);

    private void CommitState(Action commit) => _dispatcher.Invoke(() =>
    {
        commit();
        PublishViewStateCore();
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
            ConnectionPhase = phase, IsReady = PlaybackReady, HasScript = SelectedScript is not null,
            ScriptPath = SelectedScriptPath, ScriptVersion = ScriptVersion,
            OffsetMilliseconds = _offsetMilliseconds, StrokeMinimumPercent = _strokeMinimumPercent, StrokeMaximumPercent = _strokeMaximumPercent,
            CanEditOffset = available && !HandyDisconnecting && _controlsAvailable,
            CanEditStroke = available && !HandyDisconnecting && _strokeAvailable,
            CanConnect = canConnect, CanDisconnect = canDisconnect, CanAttach = canAttach, CanDetach = canDetach,
            CanPlay = canPlay, CanPause = canPause,
            CanToggleConnection = canConnect || canDisconnect, CanToggleAttachment = canAttach || canDetach,
            CanTogglePlayback = canPlay || canPause
        });
    }
    private IHandyPlaybackHost? _playbackHost;
    private readonly object _shutdownGate = new();
    private Task<HandySyncShutdownResult>? _shutdownTask;
    private int _disposed;
    internal Task DisposalCompleted { get; private set; } = Task.CompletedTask;

    public void AttachPlaybackHost(IHandyPlaybackHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (ReferenceEquals(_playbackHost, host)) return;
        var firstHost = _playbackHost is null;
        _playbackHost = host;
        if (firstHost)
            SyncTimer.Tick += async (_, _) => await SynchronizePlaybackAsync(_playbackHost);
    }

    public bool TryCreateHandyClient(IHandyConnectionHost host, out HandyApiClient? client)
    {
        ArgumentNullException.ThrowIfNull(host);
        client = null;
        if (HandyDisconnecting || IsClosing || host.IsClosing || LifetimeCts.IsCancellationRequested) return false;
        if (string.IsNullOrWhiteSpace(host.ConnectionKey))
        {
            host.Log("Cannot connect to Handy: enter a connection key first.");
            host.SetConnectionStatus("Connection key required");
            return false;
        }
        if (host.Script is null)
        {
            host.Log("Cannot connect to Handy: load a funscript first.");
            host.SetConnectionStatus("Funscript required");
            return false;
        }

        client = host.CreateHandyClient(host.ConnectionKey);
        return true;
    }

    internal async Task<string?> PrepareDeviceAsync(IHandyConnectionHost host, IHandyDevicePollHost controls, HandyApiClient client)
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
        host.SetDeviceControlsSupported(false, "firmware unknown");

        await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
        try
        {
            if (!IsCurrentHandyClient(client)) return null;
            if (!await client.IsConnectedAsync(LifetimeCts.Token))
                throw new HandyApiException("Device reports not connected. Check the connection key.");
        }
        finally { ReleaseDeviceCommandGate(client); }

        if (!IsCurrentHandyClient(client)) return null;
        host.Log("Handy device connected.");
        var firmware = await ReadFirmwareGateAsync(host, client);
        if (!IsCurrentHandyClient(client)) return null;
        if (firmware != FirmwareGateState.Supported)
        {
            host.Log("Handy connection stopped before API v3 setup: device control requires verified firmware v4+ with a recognized status. Use the manufacturer's official firmware guidance if an update is required.");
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
        host.Log("Device set to HSSP mode.");
        host.SetConnectionStatus("Measuring clock offset…");
        if (!await EstimateClockOffsetAsync(host, client)) return null;
        await ReadAndAdoptDeviceControlsAsync(controls, client);
        if (IsCurrentHandyClient(client)) await EnsureCurrentScriptInstalledAsync(host, client);
        return null;
    }

    internal async Task<bool> ValidateFirmwareAndGateAsync(IHandyConnectionHost host, HandyApiClient client) =>
        await ReadFirmwareGateAsync(host, client) == FirmwareGateState.Supported;

    private async Task<FirmwareGateState> ReadFirmwareGateAsync(IHandyConnectionHost host, HandyApiClient client)
    {
        await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
        try
        {
            if (!IsCurrentHandyClient(client)) return FirmwareGateState.Unknown;
            var info = await client.GetInfoAsync(LifetimeCts.Token);
            if (!IsCurrentHandyClient(client)) return FirmwareGateState.Unknown;
            var model = FormatDeviceDiagnosticValue(info.ModelName);
            host.Log($"Device hardware: model name {model}, model number {info.ModelNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not reported"}, model variant {info.ModelVariant?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not reported"}.");
            var state = GetFirmwareGateState(info.FirmwareVersion, info.FirmwareStatus);
            var supported = state == FirmwareGateState.Supported;
            var stateText = state switch
            {
                FirmwareGateState.UnsupportedVersion => "unsupported firmware",
                FirmwareGateState.UpdateRequired => "firmware update required",
                FirmwareGateState.Unknown => "firmware unknown",
                _ => "applied",
            };
            DeviceControlsSupported = supported;
            host.SetDeviceControlsSupported(supported, stateText);
            host.Log(supported
                ? $"Device firmware supported: {FormatDeviceDiagnosticValue(info.FirmwareVersion)}, status {info.FirmwareStatus}."
                : $"Device controls unavailable: firmware {FormatDeviceDiagnosticValue(info.FirmwareVersion)}, status {info.FirmwareStatus} ({stateText}).");
            return state;
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
        {
            if (!IsCurrentHandyClient(client)) return FirmwareGateState.Unknown;
            DeviceControlsSupported = false;
            host.SetDeviceControlsSupported(false, "firmware unknown");
            host.Log($"Could not verify device firmware; device controls are disabled: {ex.Message}");
            if (ex is HandyApiTimeoutException) throw;
            return FirmwareGateState.Unknown;
        }
        finally { ReleaseDeviceCommandGate(client); }
    }

    public async Task<bool> EstimateClockOffsetAsync(IHandyConnectionHost host, HandyApiClient client)
    {
        await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
        try
        {
            if (!IsCurrentHandyClient(client)) return false;
            var offset = await client.EstimateClockOffsetMsAsync(samples: 15, LifetimeCts.Token);
            if (!IsCurrentHandyClient(client)) return false;
            ClockOffsetMs = offset;
            host.Log($"Estimated client-server clock offset: {ClockOffsetMs} ms.");
            return true;
        }
        finally { ReleaseDeviceCommandGate(client); }
    }

    public async Task EnsureCurrentScriptInstalledAsync(IHandyConnectionHost host, HandyApiClient client,
        CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(LifetimeCts.Token, cancellationToken);
        var token = linked.Token;
        await DeviceCommandGate.WaitAsync(token);
        try
        {
            while (IsCurrentHandyClient(client))
            {
                token.ThrowIfCancellationRequested();
                var script = host.Script;
                if (script is null) return;
                var scriptVersion = host.ScriptVersion;
                if (ReferenceEquals(InstalledScriptClient, client) && InstalledScriptVersion == scriptVersion)
                    return;

                if (ReferenceEquals(InstalledScriptClient, client))
                    // Preserve setup ordering: stop the previous HSSP script,
                    // upload the replacement CSV, then configure HSSP.
                    await client.HsspStopAsync(token);
                if (!IsCurrentHandyClient(client)) return;

                host.SetConnectionStatus("Uploading script…");
                var url = await client.UploadScriptCsvAsync(script.ToCsv(), token);
                host.Log("Script upload complete; configuring HSSP.");
                if (!ShouldContinueScriptSetup(host, script, scriptVersion, token))
                    continue;

                await client.HsspSetupAsync(url, token);
                host.Log("HSSP setup complete.");
                if (!IsCurrentHandyClient(client)) return;
                InstalledScriptClient = client;
                InstalledScriptVersion = scriptVersion;

                if (ShouldContinueScriptSetup(host, script, scriptVersion, token)) return;
            }
        }
        finally { ReleaseDeviceCommandGate(client); }
    }

    public static bool IsCurrentScript(IHandyConnectionHost host, Funscript script, long version) =>
        ReferenceEquals(script, host.Script) && version == host.ScriptVersion;

    public static bool ShouldContinueScriptSetup(
        IHandyConnectionHost host, Funscript script, long version, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested && IsCurrentScript(host, script, version);

    public string ReportConnectionFailure(IHandyConnectionHost host, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is OperationCanceledException && LifetimeCts.IsCancellationRequested)
            return "Connection canceled";

        var status = exception is HandyApiTimeoutException && exception.Message.StartsWith("info:", StringComparison.Ordinal)
            ? "Firmware unverified; Handy disconnected"
            : "Handy error; see log";
        host.Log($"Handy error: {exception.Message}");
        host.ReportConnectionFailure(status);
        return status;
    }

    private enum FirmwareGateState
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

    public void AttachView(IHandySyncSessionView view) => _dispatcher.Invoke(() =>
    {
        ArgumentNullException.ThrowIfNull(view);
        if (_disposed != 0 || _views.Any(registration => ReferenceEquals(registration.View, view))) return;
        var registration = new ViewRegistration(view);
        _views.Add(registration);
        QueueSnapshot(registration, State.Current);
    });

    public void DetachView(IHandySyncSessionView view) => _dispatcher.Invoke(() =>
    {
        var registration = _views.Find(item => ReferenceEquals(item.View, view));
        if (registration is null) return;
        registration.Active = false;
        _views.Remove(registration);
    });

    public void PublishLog(string message) => _dispatcher.Invoke(() =>
    {
        foreach (var registration in _views.ToArray())
            _dispatcher.Notify(() => _dispatcher.Invoke(() =>
            {
                if (registration.Active && _disposed == 0) registration.View.OnSessionLogMessage(message);
            }));
    });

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

    private IHandySyncSessionView[] CaptureViews() => _dispatcher.Invoke(() => _views.Select(item => item.View).ToArray());

    public void PostToView(IHandySyncSessionView view, Action callback)
    {
        var registration = _dispatcher.Invoke(() => _views.Find(item => ReferenceEquals(item.View, view)));
        if (registration is null) return;
        _dispatcher.Post(() =>
        {
            if (registration.Active && _disposed == 0 && !IsClosing) callback();
        });
    }

    public void OnMpvDisconnected(MpvSession session) => _dispatcher.Post(() =>
    {
        if (_disposed == 0 && !IsClosing && ReferenceEquals(Mpv, session)) _ = DetachMpvAsync();
    });

    public HandyApiClient? Handy { get; private set; }
    public long HandyGeneration { get; private set; }
    private MpvSession? _mpv;
    public MpvSession? Mpv { get => Volatile.Read(ref _mpv); set => CommitState(() => _mpv = value); }
    private bool _mpvAttachInProgress;
    private bool _mpvDetaching;
    private bool _videoTransportPending;
    private string? _playbackFailureStatus;
    private long _playbackCommandGeneration;
    private long _playbackTransitionGeneration;
    private bool _isClosing;
    public bool IsClosing { get => _isClosing; set => CommitState(() => _isClosing = value); }
    public bool AllowClose { get; set; }
    private bool _handyDisconnecting;
    public bool HandyDisconnecting { get => _handyDisconnecting; set => CommitState(() => _handyDisconnecting = value); }

    public void ReplaceHandyClient(HandyApiClient? client) => CommitState(() =>
    {
        if (ReferenceEquals(Handy, client)) return;
        Handy = client;
        _ready = false;
        _devicePrepared = false;
        HandyGeneration++;
        PollFailureCounts.Clear();
        _offsetPollRecoveryPending = false;
        _strokePollRecoveryPending = false;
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

    internal Task<bool> DisconnectDeviceAsync(IHandyDisconnectHost host, TimeSpan drainTimeout, TimeSpan stopTimeout)
    {
        if (_disconnectTask is { IsCompleted: false }) return _disconnectTask;
        if (HandyDisconnecting) return Task.FromResult(false);
        return _disconnectTask = DisconnectDeviceCoreAsync(host, drainTimeout, stopTimeout);
    }

    private async Task<bool> DisconnectDeviceCoreAsync(IHandyDisconnectHost host, TimeSpan drainTimeout, TimeSpan stopTimeout)
    {
        var disconnect = BeginDisconnect();
        host.SetDisconnectingState();
        var drain = await DrainDisconnectAsync(drainTimeout);
        if (drain.TimedOut)
        {
            Host.Log("Disconnect drain exceeded its time budget; retaining the client until in-flight work releases the command gate.");
            host.SetDisconnectPendingState();
            _ = StopDisposeAndReleaseAsync(host, drain.GateWait, disconnect.Client, disconnect.ShouldStopDevice, stopTimeout);
            return false;
        }
        return await StopDisposeAndReleaseAsync(host, drain.GateWait, disconnect.Client, disconnect.ShouldStopDevice, stopTimeout);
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
        IHandyDisconnectHost host,
        Task gateWait,
        HandyApiClient? client,
        bool shouldStopDevice,
        TimeSpan stopTimeout)
    {
        await gateWait.ConfigureAwait(false);
        if (client is null)
        {
            DeviceCommandGate.Release();
            CompleteDisconnect(host);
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

        if (shouldStopDevice)
        {
            var stopTask = client.HsspStopForDisconnectAsync();
            try
            {
                await stopTask.WaitAsync(stopTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                host.ReportDisconnectFailure(new TimeoutException("Handy stop exceeded its disconnect time budget."));
                host.SetDisconnectPendingState();
                _ = FinishDeferredTeardownAsync(host, stopTask, client);
                return false;
            }
            catch (Exception ex)
            {
                host.ReportDisconnectFailure(ex);
            }
        }

        if (!client.PendingRequestsCompleted.IsCompleted)
        {
            host.SetDisconnectPendingState();
            _ = FinishDeferredTeardownAsync(host, Task.CompletedTask, client);
            return false;
        }
        DisposeDisconnectedClient(host, client);
        CompleteDisconnect(host);
        return true;
    }

    private async Task FinishDeferredTeardownAsync(IHandyDisconnectHost host, Task stopTask, HandyApiClient client)
    {
        try { await stopTask.ConfigureAwait(false); }
        catch (Exception ex) { host.ReportDisconnectFailure(ex); }
        finally
        {
            await client.PendingRequestsCompleted.ConfigureAwait(false);
            DisposeDisconnectedClient(host, client);
            CompleteDisconnect(host);
        }
    }

    private void CompleteDisconnect(IHandyDisconnectHost host) => _dispatcher.Invoke(() =>
    {
        // Resource cleanup has finished. Commit even if the message loop has stopped;
        // the remaining host presentation is queued and never awaited by teardown.
        _handyDisconnecting = false;
        _status = DisconnectCompletionStatus ?? (Mpv is null ? "Idle" : "Playing (no Handy)");
        DisconnectCompletionStatus = null;
        var generation = HandyGeneration;
        PublishViewStateCore();
        _dispatcher.Notify(() => _dispatcher.Invoke(() =>
        {
            if (!IsClosing && _disposed == 0 && HandyGeneration == generation && !_isConnecting && !HandyDisconnecting)
                host.SetDisconnectCompletedState(_status);
        }));
    });

    private void DisposeDisconnectedClient(IHandyDisconnectHost host, HandyApiClient client)
    {
        try { client.Dispose(); }
        catch (Exception ex) { host.ReportDisconnectFailure(ex); }
        finally { DeviceCommandGate.Release(); }
    }

    public async Task AttachMpvAsync(IHandyPlaybackHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (IsClosing || Mpv is not null || _mpvAttachInProgress || _mpvDetaching) return;
        if (!host.HasScript)
        {
            host.Log("Cannot attach to mpv: load a funscript first.");
            host.SetPlaybackFailure("Funscript required");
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
        host.SetPlaybackControls(false, false, false, false);
        var attachFailed = false;
        await SessionTransitionGate.WaitAsync();
        try
        {
            host.SetPlaybackFailure("Attaching to mpv video…");
            var session = new MpvSession();
            Mpv = session;
            _lastKnownPosition = session.PositionSeconds;
            _sincePositionUpdate.Restart();
            session.PauseChanged += paused => _ = HandleMpvPauseChangedAsync(host, session, paused);
            session.PositionChanged += seconds => _ = HandleMpvPositionChangedAsync(host, session, seconds);
            session.DurationChanged += seconds => { if (ReferenceEquals(Mpv, session)) host.OnMpvDurationChanged(session, seconds); };
            session.SpeedChanged += ignored => { _ = HandleMpvSpeedChangedAsync(host, session); };
            session.Disconnected += () => { if (ReferenceEquals(Mpv, session)) host.OnMpvDisconnected(session); };
            await session.AttachAsync(host.MpvPipe, LifetimeCts.Token);
            if (IsClosing || host.IsPlaybackClosing || transition != Volatile.Read(ref _playbackTransitionGeneration)) return;
            host.Log("Attached to mpv IPC pipe.");
            SetAttachmentObserved(true);
            host.SetMpvSessionAttached(true, session.IsPaused);
            SyncTimer.Start();
            host.SetPlaybackControls(false, true, session.IsPaused, !session.IsPaused);
            if (host.PlaybackReady && !session.IsPaused)
                await HandleMpvPauseChangedAsync(host, session, false);
        }
        catch (Exception ex) when (ex is IOException or TaskCanceledException or ArgumentException)
        {
            if (IsClosing || host.IsPlaybackClosing) return;
            host.Log("Could not attach to mpv; check that it is running and the configured IPC pipe is available.");
            attachFailed = true;
            Mpv?.Dispose();
            Mpv = null;
            SetAttachmentObserved(false);
            host.SetMpvSessionDisconnected();
        }
        finally
        {
            SessionTransitionGate.Release();
            CommitState(() => _mpvAttachInProgress = false);
            host.SetPlaybackControls(Mpv is null, Mpv is not null, Mpv?.IsPaused == true, Mpv is not null && Mpv.IsPaused == false);
        }
        if (attachFailed) host.SetPlaybackFailure("mpv attach failed; see log");
    }

    private IHandyPlaybackHost PlaybackHost => _playbackHost
        ?? throw new InvalidOperationException("The playback view host has not been attached.");

    public Task AttachMpvAsync() => AttachMpvAsync(PlaybackHost);
    public async Task HandleMpvPositionChangedAsync(IHandyPlaybackHost host, MpvSession session, double position)
    {
        if (!ReferenceEquals(Mpv, session)) return;
        PublishViewState();
        host.SetPlaybackPosition(position);
        var expected = _lastKnownPosition + (session.IsPaused ? 0 : _sincePositionUpdate.Elapsed.TotalSeconds * (session.Speed ?? 1.0));
        var isSeek = Math.Abs(position - expected) > 0.75;
        _lastKnownPosition = position;
        _sincePositionUpdate.Restart();
        var client = Handy;
        if (!host.PlaybackReady || client is null || session.Speed != 1.0 || !isSeek || session.IsPaused) return;
        var generation = Interlocked.Increment(ref _playbackCommandGeneration);
        try
        {
            await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
            try
            {
                if (!IsCurrentPlaybackContext(session, client, host)
                    || session.IsPaused || session.Speed != 1.0) return;
                await client.HsspPlayAsync(host.DeviceTimeMs(position), host.EstimatedServerTimeMs(), ct: LifetimeCts.Token);
            }
            finally { ReleaseDeviceCommandGate(client); }
            if (IsCurrentPlaybackContext(session, client, host)) host.Log($"Seek detected, resynced at {position:F1}s.");
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        { ReportPlaybackFailure(host, session, client, "Resync failed", ex, generation); }
    }

    public Task HandleMpvSpeedChangedAsync(IHandyPlaybackHost host, MpvSession session) =>
        HandleMpvPauseChangedAsync(host, session, session.IsPaused);

    internal async Task SynchronizePlaybackAsync(IHandyPlaybackHost host)
    {
        var client = Handy;
        var session = Mpv;
        if (!host.PlaybackReady || client is null || session is not { IsPaused: false, Speed: 1.0 }) return;
        var generation = Interlocked.Increment(ref _playbackCommandGeneration);
        try
        {
            await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
            try
            {
                if (!IsCurrentPlaybackContext(session, client, host)
                    || session.IsPaused || session.Speed != 1.0) return;
                await client.HsspSyncTimeAsync(host.DeviceTimeMs(session.PositionSeconds), host.EstimatedServerTimeMs(), ct: LifetimeCts.Token);
            }
            finally { ReleaseDeviceCommandGate(client); }
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        { ReportPlaybackFailure(host, session, client, "Synchronization failed", ex, generation); }
    }

    private readonly Stopwatch _sincePositionUpdate = Stopwatch.StartNew();
    private double _lastKnownPosition;

    internal bool ReportPlaybackFailure(IHandyPlaybackHost host, MpvSession session, HandyApiClient client, string prefix, Exception error, long generation)
    {
        if (!IsCurrentPlaybackContext(session, client, host) || generation != Volatile.Read(ref _playbackCommandGeneration)) return false;
        if (error is HandyApiRequestCanceledException { IsLifecycleCancellation: true }
            || (LifetimeCts.IsCancellationRequested && error is OperationCanceledException and not HandyApiTimeoutException))
            return false;
        host.Log($"{prefix}: {error.Message}");
        SetPlaybackReady(false);
        host.SetPlaybackReady(false);
        SyncTimer.Stop();
        host.SetPlaybackFailure(error is HandyApiTimeoutException ? "Handy request timed out; device state is unknown"
            : error is HandyApiRequestCanceledException ? "Handy command canceled; device state is unknown"
            : "Handy command failed; device state is unknown");
        return true;
    }
    public async Task SetVideoPausedAsync(IHandyPlaybackHost host, bool paused)
    {
        ArgumentNullException.ThrowIfNull(host);
        var session = _dispatcher.Invoke(() =>
        {
            var current = Mpv;
            if (IsClosing || _mpvAttachInProgress || _mpvDetaching || current is null || current.IsPaused == paused || _videoTransportPending) return null;
            _videoTransportPending = true;
            PublishViewStateCore();
            return current;
        });
        if (session is null) return;
        host.SetPlaybackControls(false, true, false, false);
        try
        {
            await session.SetPauseAsync(paused, LifetimeCts.Token);
            var wait = Stopwatch.StartNew();
            while (ReferenceEquals(Mpv, session) && session.IsPaused != paused && wait.Elapsed < TimeSpan.FromSeconds(2))
                await Task.Delay(25, LifetimeCts.Token);
            if (ReferenceEquals(Mpv, session) && session.IsPaused != paused)
                host.Log($"mpv did not confirm video {(paused ? "pause" : "play")}.");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TaskCanceledException)
        {
            if (IsClosing || !ReferenceEquals(Mpv, session)) return;
            var action = paused ? "pause" : "play";
            host.Log($"Could not {action} mpv video; the player may have disconnected.");
            _playbackFailureStatus = $"mpv {action} failed; player state may be unknown";
            host.SetPlaybackFailure(_playbackFailureStatus);
        }
        finally
        {
            CommitState(() => _videoTransportPending = false);
            var current = Mpv;
            host.SetPlaybackControls(current is null, current is not null, current?.IsPaused == true, current is not null && !current.IsPaused);
        }
    }

    internal async Task HandleMpvPauseChangedAsync(IHandyPlaybackHost host, MpvSession session, bool paused)
    {
        if (IsClosing || !ReferenceEquals(Mpv, session)) return;
        PublishViewState();
        host.SetPlaybackControls(false, true, !_videoTransportPending && session.IsPaused, !_videoTransportPending && !session.IsPaused);
        var client = Handy;
        if (!host.PlaybackReady || client is null)
        {
            host.SetPlaybackFailure(session.IsPaused ? "Video paused (Handy not ready)" : "Video playing (Handy not ready)");
            return;
        }
        var generation = Interlocked.Increment(ref _playbackCommandGeneration);
        try
        {
            await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
            try
            {
                if (!IsCurrentPlaybackContext(session, client, host)) return;
                if (session.Speed != 1.0)
                {
                    await client.HsspStopAsync(LifetimeCts.Token);
                    if (!IsCurrentPlaybackContext(session, client, host)) return;
                    host.Log("Device synchronization suspended: mpv playback speed must be confirmed at 1x. Restore 1x to resume.");
                    host.SetPlaybackFailure("Sync suspended: requires 1x playback");
                }
                else if (session.IsPaused)
                {
                    await client.HsspStopAsync(LifetimeCts.Token);
                    if (!IsCurrentPlaybackContext(session, client, host)) return;
                    host.Log("Playback paused; device stopped.");
                    host.SetPlaybackFailure("Paused");
                }
                else
                {
                    await client.HsspPlayAsync(host.DeviceTimeMs(session.PositionSeconds), host.EstimatedServerTimeMs(), ct: LifetimeCts.Token);
                    if (!IsCurrentPlaybackContext(session, client, host)) return;
                    host.Log("Playback resumed; device started.");
                    host.SetPlaybackFailure("Playing");
                }
            }
            finally { ReleaseDeviceCommandGate(client); }
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            if (ReportPlaybackFailure(host, session, client, "Play/stop failed", ex, generation)
                && ex is not HandyApiTimeoutException && session.Speed != 1.0)
                host.SetPlaybackFailure("Device stop failed: pause mpv and disconnect Handy");
        }
    }

    internal bool IsCurrentPlaybackContext(MpvSession session, HandyApiClient client, IHandyPlaybackHost host) =>
        ReferenceEquals(Mpv, session) && host.PlaybackReady && ReferenceEquals(Handy, client);
    public async Task DetachMpvAsync(IHandyPlaybackHost host, bool stopDevice = true)
    {
        ArgumentNullException.ThrowIfNull(host);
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
            SyncTimer.Stop();
            var session = Mpv;
            var client = Handy;
            SetPlaybackReady(host, false);
            SetAttachmentObserved(false);
            host.SetMpvSessionDisconnected();
            Mpv = null;
            session?.Dispose();
            host.SetPlaybackDuration(0);
            host.SetPlaybackControls(true, false, false, false);

            if (stopDevice && client is not null)
            {
                try { await host.StopPlaybackDeviceAsync(client); }
                catch (OperationCanceledException) when (IsClosing) { return; }
                catch (Exception ex) { host.Log($"Could not stop Handy playback: {ex.Message}"); }
                if (IsClosing || host.IsPlaybackClosing) return;
                try { await host.RestorePlaybackScriptAsync(client); }
                catch (Exception ex) when (ex is HandyApiException or IOException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
                {
                    if (ReferenceEquals(Handy, client)) host.Log($"Could not install the selected script after stopping: {ex.Message}");
                }
            }

            if (!IsClosing && !host.IsPlaybackClosing)
            {
                SetPlaybackReady(host, stopDevice && client is not null
                    && ReferenceEquals(Handy, client)
                    && ReferenceEquals(InstalledScriptClient, client)
                    && InstalledScriptVersion == ScriptVersion);
                host.SetPlaybackFailure(_playbackFailureStatus ?? (host.PlaybackReady ? "Handy ready" : "Idle"));
                _playbackFailureStatus = null;
            }
        }
        finally
        {
            SessionTransitionGate.Release();
            CommitState(() => _mpvDetaching = false);
        }
    }

    private void SetPlaybackReady(IHandyPlaybackHost host, bool ready)
    {
        SetPlaybackReady(ready);
        host.SetPlaybackReady(ready);
    }
    public Task DetachMpvAsync() => DetachMpvAsync(PlaybackHost);

    public Task<HandySyncShutdownResult> ShutdownAsync(
        IHandyShutdownHost shutdownHost,
        IHandyPlaybackHost playbackHost,
        IHandyDisconnectHost disconnectHost,
        TimeSpan transitionTimeout,
        TimeSpan drainTimeout,
        TimeSpan stopTimeout)
    {
        ArgumentNullException.ThrowIfNull(shutdownHost);
        ArgumentNullException.ThrowIfNull(playbackHost);
        ArgumentNullException.ThrowIfNull(disconnectHost);
        lock (_shutdownGate)
        {
            if (_shutdownTask is not null) return _shutdownTask;
            _shutdownTask = ShutdownCoreAsync(shutdownHost, playbackHost, disconnectHost, transitionTimeout, drainTimeout, stopTimeout);
            return _shutdownTask;
        }
    }

    private async Task<HandySyncShutdownResult> ShutdownCoreAsync(
        IHandyShutdownHost shutdownHost,
        IHandyPlaybackHost playbackHost,
        IHandyDisconnectHost disconnectHost,
        TimeSpan transitionTimeout,
        TimeSpan drainTimeout,
        TimeSpan stopTimeout)
    {
        shutdownHost.SetShutdownStartedState();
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
            transitionAcquired = await SessionTransitionGate.WaitAsync(transitionTimeout);
            if (!transitionAcquired)
            {
                timedOut = true;
                shutdownHost.SetShutdownPendingState();
            }
            else
            {
                var session = Mpv;
                Mpv = null;
                playbackHost.SetPlaybackReady(false);
                playbackHost.SetMpvSessionDisconnected();
                session?.Dispose();
                playbackHost.SetPlaybackDuration(0);
            }
        }
        catch (Exception ex)
        {
            shutdownHost.ReportShutdownFailure(ex);
        }
        finally
        {
            if (transitionAcquired) SessionTransitionGate.Release();
        }

        var disconnected = await DisconnectDeviceAsync(disconnectHost,
            timedOut ? TimeSpan.Zero : drainTimeout, stopTimeout);
        if (!disconnected)
        {
            timedOut = true;
            shutdownHost.SetShutdownPendingState();
        }

        shutdownHost.SetShutdownCompletedState();
        return new(!timedOut, timedOut, false);
    }
    public async Task<bool> ConnectHandyAsync()
    {
        var admitted = _dispatcher.Invoke(() =>
        {
            if (IsClosing || HandyDisconnecting || _isConnecting || Handy is not null) return false;
            _isConnecting = true;
            PublishViewStateCore();
            return true;
        });
        if (!admitted) return false;
        try { return await _connectHandy(); }
        finally { CommitState(() => _isConnecting = false); }
    }
    public Task ToggleVideoPausedAsync() => Mpv is { } session
        ? SetVideoPausedAsync(!session.IsPaused) : Task.CompletedTask;

    public async Task SeekVideoRelativeAsync(double seconds)
    {
        var session = Mpv;
        if (IsClosing || _mpvAttachInProgress || _mpvDetaching || _videoTransportPending || session is null) return;
        try { await session.SeekRelativeAsync(seconds, LifetimeCts.Token); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TaskCanceledException)
        {
            if (!IsClosing && ReferenceEquals(Mpv, session))
                Host.Log("Could not seek mpv video; check that the player is still attached.");
        }
    }

    public Task DisconnectHandyAsync() => _disconnectHandy();
    public Task SetVideoPausedAsync(bool paused) =>
        SetVideoPausedAsync(PlaybackHost, paused);
    public void SetOffset(int milliseconds)
    {
        if (IsClosing || HandyDisconnecting || !_controlsAvailable) return;
        OffsetEditVersion++;
        OffsetWriteFailed = false;
        AcceptOffset(milliseconds);
        Host.ApplyAcceptedOffset(milliseconds);
        ScheduleOffsetWrite(milliseconds);
    }
    public void SetStrokeRange(int minimumPercent, int maximumPercent)
    {
        if (IsClosing || HandyDisconnecting || !_strokeAvailable) return;
        StrokeEditVersion++;
        StrokeWriteFailed = false;
        StrokeMinAbsolute = null;
        StrokeMaxAbsolute = null;
        AcceptStroke(minimumPercent, maximumPercent);
        Host.ApplyAcceptedStrokeRange(new HandyApiClient.SliderStroke
        {
            Min = DeviceControlLogic.ToRelativeStroke(minimumPercent),
            Max = DeviceControlLogic.ToRelativeStroke(maximumPercent)
        });
        ScheduleStrokeWrite(minimumPercent, maximumPercent);
    }

    public void ScheduleOffsetWrite(int offset)
    {
        var client = Handy;
        if (client is null || !IsCurrentHandyClient(client) || !DeviceControlsSupported) return;
        OffsetWriteCts?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(LifetimeCts.Token);
        OffsetWriteCts = cancellation;
        _ = WriteOffsetAfterDebounceAsync(client, offset, cancellation);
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
                OffsetWriteFailed = false;
                OffsetInitialReadFailed = false;
                LastDeviceOffset = offset;
                Host.SetOffsetState("applied");
                _offsetPollRecoveryPending = false;
                Host.Log($"Device offset applied: {offset} ms.");
            }
            finally { OffsetWriteInFlight = false; ReleaseDeviceCommandGate(client); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (IsCurrentHandyClient(client) && !token.IsCancellationRequested && ReferenceEquals(OffsetWriteCts, cancellation))
            {
                OffsetWriteFailed = true;
                Host.SetOffsetState("not confirmed");
                var failure = ex is HandyApiTimeoutException ? "timed out" : "failed";
                Host.Log($"Device offset write {failure}: {ex.Message}");
            }
        }
        finally
        {
            if (ReferenceEquals(OffsetWriteCts, cancellation)) OffsetWriteCts = null;
            cancellation.Dispose();
        }
    }

    public void ScheduleStrokeWrite(int minimum, int maximum)
    {
        var client = Handy;
        if (client is null || !IsCurrentHandyClient(client) || !DeviceControlsSupported || !HasDeviceSlider) return;
        StrokeWriteCts?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(LifetimeCts.Token);
        StrokeWriteCts = cancellation;
        _ = WriteStrokeAfterDebounceAsync(client, minimum, maximum, cancellation);
    }

    public async Task PollDeviceValuesAsync(IHandyDevicePollHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (DevicePollBusy || Handy is null || !DeviceControlsSupported || HandyDisconnecting || IsClosing) return;
        DevicePollBusy = true;
        if (!await DeviceCommandGate.WaitAsync(0)) { DevicePollBusy = false; return; }

        var client = Handy;
        var offsetVersion = OffsetEditVersion;
        var strokeVersion = StrokeEditVersion;
        var endpoint = "hstp/offset";
        try
        {
            var offset = await client.GetOffsetAsync(LifetimeCts.Token);
            if (!IsCurrentPollClient(client)) return;
            PollFailureCounts.Remove(endpoint);
            var mayApplyOffset = DeviceControlLogic.ShouldApplyPolledValue(
                offsetVersion, OffsetEditVersion,
                OffsetWriteCts is not null || OffsetWriteFailed, OffsetWriteInFlight,
                host.CapturePollSnapshot().OffsetBeingAdjusted || CaptureViews().Any(view => view.IsAdjustingOffset));
            var canAdoptOffset = mayApplyOffset
                && (!OffsetInitialReadFailed || offsetVersion == OffsetInitialReadEditVersion);
            if (canAdoptOffset && LastDeviceOffset != offset)
            {
                var changed = LastDeviceOffset is int previous && previous != offset;
                OffsetInitialReadFailed = false;
                AcceptOffset(offset);
                host.AdoptOffset(offset, changed);
                LastDeviceOffset = offset;
                _offsetPollRecoveryPending = false;
            }
            else if (_offsetPollRecoveryPending && LastDeviceOffset == offset && canAdoptOffset)
            {
                host.MarkOffsetApplied();
                _offsetPollRecoveryPending = false;
            }

            if (HasDeviceSlider && IsCurrentPollClient(client))
            {
                endpoint = "slider/stroke";
                var stroke = await client.GetStrokeAsync(LifetimeCts.Token);
                if (!IsCurrentPollClient(client)) return;
                PollFailureCounts.Remove(endpoint);
                var adjusting = host.CapturePollSnapshot();
                var mayApplyStroke = DeviceControlLogic.ShouldApplyPolledValue(
                    strokeVersion, StrokeEditVersion,
                    StrokeWriteCts is not null || StrokeWriteFailed, StrokeWriteInFlight,
                    adjusting.StrokeBeingAdjusted || CaptureViews().Any(view => view.IsAdjustingStroke));
                var canAdoptStroke = mayApplyStroke
                    && (!StrokeInitialReadFailed || strokeVersion == StrokeInitialReadEditVersion);
                if (canAdoptStroke)
                {
                    var changed = LastDeviceStroke is { } previous
                        && (previous.Min != stroke.Min || previous.Max != stroke.Max);
                    var firstRead = LastDeviceStroke is null;
                    StrokeInitialReadFailed = false;
                    LastDeviceStroke = stroke;
                    StrokeMinAbsolute = stroke.MinAbsolute;
                    StrokeMaxAbsolute = stroke.MaxAbsolute;
                    if (changed || firstRead)
                    {
                        AcceptStroke(DeviceControlLogic.FromRelativeStroke(stroke.Min), DeviceControlLogic.FromRelativeStroke(stroke.Max));
                        host.AdoptStroke(stroke, changed);
                    }
                    else if (_strokePollRecoveryPending) host.MarkStrokeApplied();
                    _strokePollRecoveryPending = false;
                }
            }

            DevicePollTick++;
            if (HasDeviceSlider && DevicePollTick % 3 == 0 && IsCurrentPollClient(client))
            {
                endpoint = "slider/state";
                await UpdateTemperatureAsync(host, client);
                if (!IsCurrentPollClient(client)) return;
                PollFailureCounts.Remove(endpoint);
            }
        }
        catch (OperationCanceledException) when (LifetimeCts.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (!IsCurrentPollClient(client)) return;
            var failureCount = PollFailureCounts.GetValueOrDefault(endpoint) + 1;
            PollFailureCounts[endpoint] = failureCount;
            if (endpoint == "slider/state")
            {
                TemperatureBand = DeviceTemperatureBand.Normal;
                host.UpdateTemperature(TemperatureBand, null);
            }
            if (failureCount >= 3)
            {
                if (endpoint == "hstp/offset" && !OffsetWriteFailed)
                {
                    _offsetPollRecoveryPending = true;
                    host.MarkOffsetUnknown();
                }
                if (endpoint == "slider/stroke" && !StrokeWriteFailed)
                {
                    _strokePollRecoveryPending = true;
                    host.MarkStrokeUnknown();
                }
            }
            host.ReportPollFailure(endpoint, ex, failureCount);
        }
        finally
        {
            ReleaseDeviceCommandGate(client);
            DevicePollBusy = false;
        }
    }

    internal async Task UpdateTemperatureAsync(IHandyDevicePollHost host, HandyApiClient client)
    {
        if (!IsCurrentPollClient(client)) return;
        var state = await client.GetSliderStateAsync(LifetimeCts.Token);
        if (!IsCurrentPollClient(client)) return;
        var previous = TemperatureBand;
        var trigger = TemperatureHighTrigger ?? 75;
        TemperatureBand = DeviceControlLogic.GetTemperatureBand(previous, state.MotorTemperature, trigger, TemperatureHysteresis ?? 10);
        host.UpdateTemperature(TemperatureBand, state.MotorTemperature);
        if (previous != TemperatureBand)
            host.Log($"Motor temperature state: {previous} -> {TemperatureBand} ({state.MotorTemperature:F1} °C, trigger {trigger:F1} °C).");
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

    internal async Task ReadAndAdoptDeviceControlsAsync(IHandyDevicePollHost host, HandyApiClient client)
    {
        if (!DeviceControlsSupported) return;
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
                    Host.SetStrokeState("capabilities unavailable");
                    host.Log("Device slider capability is missing or invalid; stroke controls are disabled.");
                }
                else
                {
                    HasDeviceSlider = capabilities.SliderCount > 0;
                    if (!HasDeviceSlider)
                    {
                        Host.SetStrokeState("no slider");
                        host.Log("Device has no slider; stroke controls are disabled.");
                    }
                }
            }
            catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
            {
                if (!IsCurrentHandyClient(client)) return;
                if (ex is HandyApiTimeoutException) throw;
                HasDeviceSlider = false;
                Host.SetStrokeState("capabilities unavailable");
                host.Log($"Could not read device capabilities: {ex.Message}");
            }

            try
            {
                var settings = await client.GetSliderSettingsAsync(LifetimeCts.Token);
                if (!IsCurrentHandyClient(client)) return;
                TemperatureHighTrigger = settings.TemperatureHighTrigger;
                TemperatureHysteresis = settings.TemperatureHysteresis;
                host.ShowSliderSettings(settings);
            }
            catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
            {
                if (!IsCurrentHandyClient(client)) return;
                if (ex is HandyApiTimeoutException) throw;
                TemperatureHighTrigger = null;
                TemperatureHysteresis = null;
                host.ShowSliderSettings(null);
                host.Log($"Could not read physical slider settings: {ex.Message}");
            }

            try
            {
                var currentOffset = await client.GetOffsetAsync(LifetimeCts.Token);
                if (!IsCurrentHandyClient(client)) return;
                OffsetInitialReadFailed = false;
                OffsetWriteFailed = false;
                LastDeviceOffset = currentOffset;
                host.Log($"Device HSTP offset on connect: {currentOffset} ms.");
                AcceptOffset(currentOffset);
                Host.ApplyAcceptedOffset(currentOffset);
                Host.SetOffsetState("applied");
                _offsetPollRecoveryPending = false;
            }
            catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
            {
                if (!IsCurrentHandyClient(client)) return;
                if (ex is HandyApiTimeoutException) throw;
                OffsetInitialReadFailed = true;
                OffsetInitialReadEditVersion = OffsetEditVersion;
                OffsetWriteFailed = false;
                Host.SetOffsetState("not applied");
                host.Log($"Could not read device offset: {ex.Message}");
            }

            if (HasDeviceSlider)
            {
                try
                {
                    var currentStroke = await client.GetStrokeAsync(LifetimeCts.Token);
                    if (!IsCurrentHandyClient(client)) return;
                    StrokeInitialReadFailed = false;
                    StrokeWriteFailed = false;
                    LastDeviceStroke = currentStroke;
                    host.Log($"Device stroke on connect: {currentStroke.Min:P0}-{currentStroke.Max:P0} "
                        + $"({currentStroke.MinAbsolute:F1}-{currentStroke.MaxAbsolute:F1} mm).");
                    StrokeMinAbsolute = currentStroke.MinAbsolute;
                    StrokeMaxAbsolute = currentStroke.MaxAbsolute;
                    AcceptStroke(DeviceControlLogic.FromRelativeStroke(currentStroke.Min), DeviceControlLogic.FromRelativeStroke(currentStroke.Max));
                    Host.ApplyAcceptedStrokeRange(currentStroke);
                    Host.SetStrokeState("applied");
                    _strokePollRecoveryPending = false;
                }
                catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
                {
                    if (!IsCurrentHandyClient(client)) return;
                    if (ex is HandyApiTimeoutException) throw;
                    StrokeInitialReadFailed = true;
                    StrokeInitialReadEditVersion = StrokeEditVersion;
                    StrokeWriteFailed = false;
                    Host.SetStrokeState("not applied");
                    host.Log($"Could not read device stroke: {ex.Message}");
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

        if (DeviceControlsSupported && ReferenceEquals(Handy, client) && !HandyDisconnecting
            && !IsClosing && !LifetimeCts.IsCancellationRequested)
        {
            SetControlAvailability(true, HasDeviceSlider);
            host.EnableDeviceControls(HasDeviceSlider);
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
                StrokeWriteFailed = false;
                StrokeInitialReadFailed = false;
                LastDeviceStroke = accepted;
                StrokeMinAbsolute = accepted.MinAbsolute;
                StrokeMaxAbsolute = accepted.MaxAbsolute;
                AcceptStroke(DeviceControlLogic.FromRelativeStroke(accepted.Min), DeviceControlLogic.FromRelativeStroke(accepted.Max));
                Host.ApplyAcceptedStrokeRange(accepted);
                Host.SetStrokeState("applied");
                _strokePollRecoveryPending = false;
                Host.Log($"Device stroke applied: {accepted.Min:P0}-{accepted.Max:P0} ({accepted.MinAbsolute:F1}-{accepted.MaxAbsolute:F1} mm).");
            }
            finally { StrokeWriteInFlight = false; ReleaseDeviceCommandGate(client); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (IsCurrentHandyClient(client) && !token.IsCancellationRequested && ReferenceEquals(StrokeWriteCts, cancellation))
            {
                StrokeWriteFailed = true;
                Host.SetStrokeState("not confirmed");
                var failure = ex is HandyApiTimeoutException ? "timed out" : "failed";
                Host.Log($"Device stroke write {failure}: {ex.Message}");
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
            foreach (var registration in _views) registration.Active = false;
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
