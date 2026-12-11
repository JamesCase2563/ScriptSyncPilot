using ScriptSyncPilot.Common;

using System.Diagnostics;

namespace ScriptSyncPilot.HandySync;

/// <summary>
/// Shared command boundary for the normal and minimal views. The current
/// MainForm supplies the existing lifecycle implementations; the controller
/// owns the public session surface so a second view never reaches into form
/// controls or creates a competing session.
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
    public long ScriptVersion;
    public HandyApiClient? InstalledScriptClient;
    public long InstalledScriptVersion = -1;

    private readonly Func<Task> _attachMpv;
    private readonly Func<Task> _detachMpv;
    private readonly Func<Task<bool>> _connectHandy;
    private readonly Func<Task> _disconnectHandy;
    private readonly Func<bool, Task> _setVideoPaused;
    private readonly Action<int> _setOffset;
    private readonly Action<int, int> _setStrokeRange;
    private readonly List<IHandySyncSessionView> _views = [];
    private readonly HashSet<HandyApiClient> _teardownClients = [];
    private readonly object _teardownGate = new();
    private HandyConnectionState _connectionState = new(0, false, false, false, true, -1, "Idle", null);

    public HandySyncSessionController(
        IHandySyncSessionHost host,
        HandySyncSessionState state,
        Func<Task> attachMpv,
        Func<Task> detachMpv,
        Func<Task<bool>> connectHandy,
        Func<Task> disconnectHandy,
        Func<bool, Task> setVideoPaused,
        Action<int> setOffset,
        Action<int, int> setStrokeRange)
    {
        Host = host ?? throw new ArgumentNullException(nameof(host));
        State = state ?? throw new ArgumentNullException(nameof(state));
        _attachMpv = attachMpv ?? throw new ArgumentNullException(nameof(attachMpv));
        _detachMpv = detachMpv ?? throw new ArgumentNullException(nameof(detachMpv));
        _connectHandy = connectHandy ?? throw new ArgumentNullException(nameof(connectHandy));
        _disconnectHandy = disconnectHandy ?? throw new ArgumentNullException(nameof(disconnectHandy));
        _setVideoPaused = setVideoPaused ?? throw new ArgumentNullException(nameof(setVideoPaused));
        _setOffset = setOffset ?? throw new ArgumentNullException(nameof(setOffset));
        _setStrokeRange = setStrokeRange ?? throw new ArgumentNullException(nameof(setStrokeRange));
        State.Changed += OnStateChanged;
    }

    public HandySyncSessionState State { get; }
    public IHandySyncSessionHost Host { get; }
    public HandyConnectionState ConnectionState => _connectionState;
    public event Action<HandyConnectionState>? ConnectionStateChanged;
    private IHandyPlaybackHost? _playbackHost;
    private readonly object _shutdownGate = new();
    private Task<HandySyncShutdownResult>? _shutdownTask;
    private int _disposed;

    public void AttachPlaybackHost(IHandyPlaybackHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (ReferenceEquals(_playbackHost, host)) return;
        _playbackHost = host;
        SyncTimer.Tick += async (_, _) => await SynchronizePlaybackAsync(host);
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

    public async Task<bool> ValidateFirmwareAndGateAsync(IHandyConnectionHost host, HandyApiClient client)
    {
        await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
        try
        {
            if (!IsCurrentHandyClient(client)) return false;
            var info = await client.GetInfoAsync(LifetimeCts.Token);
            var state = GetFirmwareGateState(info.FirmwareVersion, info.FirmwareStatus);
            var supported = state == FirmwareGateState.Supported;
            var stateText = state switch
            {
                FirmwareGateState.UnsupportedVersion => "unsupported firmware",
                FirmwareGateState.UpdateRequired => "firmware update required",
                FirmwareGateState.Unknown => "firmware unknown",
                _ => "applied",
            };
            host.SetDeviceControlsSupported(supported, stateText);
            host.Log(supported
                ? $"Device firmware supported: {info.FirmwareVersion ?? "not reported"}, status {info.FirmwareStatus}."
                : $"Device controls unavailable: firmware {info.FirmwareVersion ?? "not reported"}, status {info.FirmwareStatus} ({stateText}).");
            DeviceControlsSupported = supported;
            return supported;
        }
        finally { DeviceCommandGate.Release(); }
    }

    public async Task<bool> EstimateClockOffsetAsync(IHandyConnectionHost host, HandyApiClient client)
    {
        await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
        try
        {
            if (!IsCurrentHandyClient(client)) return false;
            ClockOffsetMs = await client.EstimateClockOffsetMsAsync(samples: 15, LifetimeCts.Token);
            host.Log($"Estimated client-server clock offset: {ClockOffsetMs} ms.");
            return true;
        }
        finally { DeviceCommandGate.Release(); }
    }

    public async Task EnsureCurrentScriptInstalledAsync(IHandyConnectionHost host, HandyApiClient client)
    {
        await DeviceCommandGate.WaitAsync(LifetimeCts.Token);
        try
        {
            while (IsCurrentHandyClient(client))
            {
                var script = host.Script;
                if (script is null) return;
                var scriptVersion = host.ScriptVersion;
                if (ReferenceEquals(InstalledScriptClient, client) && InstalledScriptVersion == scriptVersion)
                    return;

                if (ReferenceEquals(InstalledScriptClient, client))
                    // Preserve setup ordering: stop the previous HSSP script,
                    // upload the replacement CSV, then configure HSSP.
                    await client.HsspStopAsync(LifetimeCts.Token);
                if (!IsCurrentHandyClient(client)) return;

                host.SetConnectionStatus("Uploading script…");
                var url = await client.UploadScriptCsvAsync(script.ToCsv(), LifetimeCts.Token);
                host.Log("Script upload complete; configuring HSSP.");
                if (!ShouldContinueScriptSetup(host, script, scriptVersion, LifetimeCts.Token))
                    continue;

                await client.HsspSetupAsync(url, LifetimeCts.Token);
                host.Log("HSSP setup complete.");
                InstalledScriptClient = client;
                InstalledScriptVersion = scriptVersion;

                if (ShouldContinueScriptSetup(host, script, scriptVersion, LifetimeCts.Token)) return;
            }
        }
        finally { DeviceCommandGate.Release(); }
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

    private enum FirmwareGateState { Unknown, UnsupportedVersion, UpdateRequired, Supported }

    private static FirmwareGateState GetFirmwareGateState(string? versionText, int? status)
    {
        if (string.IsNullOrWhiteSpace(versionText) || !Version.TryParse(versionText, out var version))
            return FirmwareGateState.Unknown;
        if (version.Major < 4) return FirmwareGateState.UnsupportedVersion;
        return status == 2 ? FirmwareGateState.UpdateRequired : FirmwareGateState.Supported;
    }

    public void PublishConnectionState(HandyConnectionState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Generation < _connectionState.Generation) return;
        if (state == _connectionState) return;
        _connectionState = state;
        ConnectionStateChanged?.Invoke(state);
    }

    public void AttachView(IHandySyncSessionView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (_views.Contains(view)) return;
        _views.Add(view);
        view.OnSessionStateChanged(State.Current);
    }

    public void DetachView(IHandySyncSessionView view) => _views.Remove(view);

    public void PublishLog(string message)
    {
        foreach (var view in _views.ToArray()) view.OnSessionLogMessage(message);
    }

    private void OnStateChanged(HandySyncSessionViewState state)
    {
        foreach (var view in _views.ToArray()) view.OnSessionStateChanged(state);
    }
    public HandyApiClient? Handy { get; set; }
    public long HandyGeneration { get; private set; }
    public MpvSession? Mpv { get; set; }
    private bool _mpvAttachInProgress;
    private bool _mpvDetaching;
    private bool _videoTransportPending;
    private string? _playbackFailureStatus;
    private long _playbackCommandGeneration;
    private long _playbackTransitionGeneration;
    public bool IsClosing { get; set; }
    public bool AllowClose { get; set; }
    public bool HandyDisconnecting { get; set; }

    public void ReplaceHandyClient(HandyApiClient? client)
    {
        if (ReferenceEquals(Handy, client)) return;
        Handy = client;
        HandyGeneration++;
    }

    public bool IsCurrentHandyClient(HandyApiClient? client) =>
        client is not null && ReferenceEquals(Handy, client) && !HandyDisconnecting && !IsClosing;

    public DisconnectPreparation BeginDisconnect()
    {
        if (HandyDisconnecting) return new(null, false);
        HandyDisconnecting = true;
        DevicePollTimer.Stop();
        PollFailureCounts.Clear();
        OffsetWriteCts?.Cancel();
        StrokeWriteCts?.Cancel();
        OffsetWriteCts = null;
        StrokeWriteCts = null;

        var client = Handy;
        var shouldStopDevice = ShouldStopDeviceOnDisconnect(InstalledScriptClient, client);
        ReplaceHandyClient(null);
        InstalledScriptClient = null;
        InstalledScriptVersion = -1;
        client?.CancelPendingRequests();
        return new(client, shouldStopDevice);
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
            host.SetDisconnectCompletedState("Disconnected");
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
                _ = FinishDeferredTeardownAsync(host, stopTask, client);
                return false;
            }
            catch (Exception ex)
            {
                host.ReportDisconnectFailure(ex);
            }
        }

        await client.PendingRequestsCompleted.ConfigureAwait(false);
        DisposeDisconnectedClient(host, client);
        host.SetDisconnectCompletedState("Disconnected");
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
            host.SetDisconnectCompletedState("Disconnected");
        }
    }

    private void DisposeDisconnectedClient(IHandyDisconnectHost host, HandyApiClient client)
    {
        try { client.Dispose(); }
        catch (Exception ex) { host.ReportDisconnectFailure(ex); }
        finally { DeviceCommandGate.Release(); }
    }

    public async Task AttachMpvAsync(IHandyPlaybackHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (Mpv is not null || _mpvAttachInProgress) return;
        if (!host.HasScript)
        {
            host.Log("Cannot attach to mpv: load a funscript first.");
            host.SetPlaybackFailure("Funscript required");
            return;
        }

        var transition = Interlocked.Increment(ref _playbackTransitionGeneration);
        _mpvAttachInProgress = true;
        host.SetMpvAttachInProgress(true);
        host.SetPlaybackControls(false, false, false, false);
        await SessionTransitionGate.WaitAsync();
        try
        {
            host.SetPlaybackFailure("Attaching to mpv video…");
            var session = new MpvSession();
            Mpv = session;
            session.PauseChanged += paused => _ = HandleMpvPauseChangedAsync(host, session, paused);
            session.PositionChanged += seconds => _ = HandleMpvPositionChangedAsync(host, session, seconds);
            session.DurationChanged += seconds => { if (ReferenceEquals(Mpv, session)) host.OnMpvDurationChanged(session, seconds); };
            session.SpeedChanged += ignored => { _ = HandleMpvSpeedChangedAsync(host, session); };
            session.Disconnected += () => { if (ReferenceEquals(Mpv, session)) host.OnMpvDisconnected(session); };
            await session.AttachAsync(host.MpvPipe, LifetimeCts.Token);
            if (IsClosing || host.IsPlaybackClosing || transition != Volatile.Read(ref _playbackTransitionGeneration)) return;
            host.Log("Attached to mpv IPC pipe.");
            host.SetMpvSessionAttached(true, session.IsPaused);
            SyncTimer.Start();
            host.SetPlaybackControls(false, true, session.IsPaused, !session.IsPaused);
            if (host.PlaybackReady && !session.IsPaused)
                await host.OnMpvPauseChangedAsync(session, false);
        }
        catch (Exception ex) when (ex is IOException or TaskCanceledException or ArgumentException)
        {
            if (IsClosing || host.IsPlaybackClosing) return;
            host.Log("Could not attach to mpv; check that it is running and the configured IPC pipe is available.");
            await DetachMpvAsync(host, stopDevice: false);
            host.SetPlaybackFailure("mpv attach failed; see log");
        }
        finally
        {
            SessionTransitionGate.Release();
            _mpvAttachInProgress = false;
            host.SetMpvAttachInProgress(false);
            host.SetPlaybackControls(Mpv is null, Mpv is not null, Mpv?.IsPaused == true, Mpv is not null && Mpv.IsPaused == false);
        }
    }

    public Task AttachMpvAsync() => _attachMpv();
    public async Task HandleMpvPositionChangedAsync(IHandyPlaybackHost host, MpvSession session, double position)
    {
        if (!ReferenceEquals(Mpv, session)) return;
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
                if (!IsCurrentPlaybackContext(session, client, host)) return;
                await client.HsspPlayAsync(host.DeviceTimeMs(position), host.EstimatedServerTimeMs(), ct: LifetimeCts.Token);
            }
            finally { DeviceCommandGate.Release(); }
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
                if (!IsCurrentPlaybackContext(session, client, host)) return;
                await client.HsspSyncTimeAsync(host.DeviceTimeMs(session.PositionSeconds), host.EstimatedServerTimeMs(), ct: LifetimeCts.Token);
            }
            finally { DeviceCommandGate.Release(); }
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        { ReportPlaybackFailure(host, session, client, "Synchronization failed", ex, generation); }
    }

    private readonly Stopwatch _sincePositionUpdate = Stopwatch.StartNew();
    private double _lastKnownPosition;

    internal void ReportPlaybackFailure(IHandyPlaybackHost host, MpvSession session, HandyApiClient client, string prefix, Exception error, long generation)
    {
        if (!IsCurrentPlaybackContext(session, client, host) || generation != Volatile.Read(ref _playbackCommandGeneration)) return;
        host.Log($"{prefix}: {error.Message}");
        host.SetPlaybackReady(false);
        SyncTimer.Stop();
        host.SetPlaybackFailure("Handy command failed; device state is unknown");
    }
    public async Task SetVideoPausedAsync(IHandyPlaybackHost host, bool paused)
    {
        ArgumentNullException.ThrowIfNull(host);
        var session = Mpv;
        if (session is null || !ReferenceEquals(session, Mpv) || session.IsPaused == paused || _videoTransportPending) return;
        _videoTransportPending = true;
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
            var action = paused ? "pause" : "play";
            host.Log($"Could not {action} mpv video; the player may have disconnected.");
            _playbackFailureStatus = $"mpv {action} failed; player state may be unknown";
            host.SetPlaybackFailure(_playbackFailureStatus);
        }
        finally
        {
            _videoTransportPending = false;
            var current = Mpv;
            host.SetPlaybackControls(current is null, current is not null, current?.IsPaused == true, current is not null && !current.IsPaused);
        }
    }

    private async Task HandleMpvPauseChangedAsync(IHandyPlaybackHost host, MpvSession session, bool paused)
    {
        if (!ReferenceEquals(Mpv, session)) return;
        _videoTransportPending = false;
        host.SetPlaybackControls(false, true, session.IsPaused, !session.IsPaused);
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
            finally { DeviceCommandGate.Release(); }
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            if (IsCurrentPlaybackContext(session, client, host) && generation == Volatile.Read(ref _playbackCommandGeneration))
            {
                host.Log($"Play/stop failed: {ex.Message}");
                host.SetPlaybackReady(false);
                SyncTimer.Stop();
                host.SetPlaybackFailure("Handy command failed; device state is unknown");
            }
        }
    }

    internal bool IsCurrentPlaybackContext(MpvSession session, HandyApiClient client, IHandyPlaybackHost host) =>
        ReferenceEquals(Mpv, session) && host.PlaybackReady && ReferenceEquals(Handy, client);
    public async Task DetachMpvAsync(IHandyPlaybackHost host, bool stopDevice = true)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (_mpvDetaching) return;
        Interlocked.Increment(ref _playbackTransitionGeneration);
        _mpvDetaching = true;
        host.SetMpvDetaching(true);
        await SessionTransitionGate.WaitAsync();
        try
        {
            SyncTimer.Stop();
            var session = Mpv;
            var client = Handy;
            SetPlaybackReady(host, false);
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
                SetPlaybackReady(host, stopDevice && client is not null && ReferenceEquals(Handy, client));
                host.SetPlaybackFailure(host.ConsumePlaybackFailureStatus() ?? (host.PlaybackReady ? "Handy ready" : "Idle"));
            }
        }
        finally
        {
            SessionTransitionGate.Release();
            _mpvDetaching = false;
            host.SetMpvDetaching(false);
        }
    }

    private static void SetPlaybackReady(IHandyPlaybackHost host, bool ready) => host.SetPlaybackReady(ready);
    public Task DetachMpvAsync() => _detachMpv();

    public Task<HandySyncShutdownResult> ShutdownAsync(
        IHandyShutdownHost shutdownHost,
        IHandyPlaybackHost playbackHost,
        IHandyDisconnectHost disconnectHost,
        TimeSpan transitionTimeout,
        TimeSpan stopTimeout)
    {
        ArgumentNullException.ThrowIfNull(shutdownHost);
        ArgumentNullException.ThrowIfNull(playbackHost);
        ArgumentNullException.ThrowIfNull(disconnectHost);
        lock (_shutdownGate)
        {
            if (_shutdownTask is not null) return _shutdownTask;
            _shutdownTask = ShutdownCoreAsync(shutdownHost, playbackHost, disconnectHost, transitionTimeout, stopTimeout);
            return _shutdownTask;
        }
    }

    private async Task<HandySyncShutdownResult> ShutdownCoreAsync(
        IHandyShutdownHost shutdownHost,
        IHandyPlaybackHost playbackHost,
        IHandyDisconnectHost disconnectHost,
        TimeSpan transitionTimeout,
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
            transitionAcquired = await SessionTransitionGate.WaitAsync(transitionTimeout).ConfigureAwait(false);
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

        var disconnect = BeginDisconnect();
        // If the playback transition missed its shutdown deadline, do not wait
        // behind the same device gate again. Deferred teardown owns the gate
        // until the in-flight transport releases it.
        var drain = await DrainDisconnectAsync(timedOut ? TimeSpan.Zero : TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        if (drain.TimedOut)
        {
            timedOut = true;
            shutdownHost.SetShutdownPendingState();
            _ = StopDisposeAndReleaseAsync(disconnectHost, drain.GateWait, disconnect.Client, disconnect.ShouldStopDevice, stopTimeout);
        }
        else
        {
            await StopDisposeAndReleaseAsync(disconnectHost, drain.GateWait, disconnect.Client, disconnect.ShouldStopDevice, stopTimeout).ConfigureAwait(false);
        }

        shutdownHost.SetShutdownCompletedState();
        return new(!timedOut, timedOut, false);
    }
    public Task<bool> ConnectHandyAsync() => _connectHandy();
    public Task DisconnectHandyAsync() => _disconnectHandy();
    public Task SetVideoPausedAsync(bool paused) => _setVideoPaused(paused);
    public void SetOffset(int milliseconds) => _setOffset(milliseconds);
    public void SetStrokeRange(int minimumPercent, int maximumPercent) => _setStrokeRange(minimumPercent, maximumPercent);

    public void ScheduleOffsetWrite(int offset)
    {
        var client = Handy;
        if (client is null || !DeviceControlsSupported || HandyDisconnecting) return;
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
                Host.Log($"Device offset applied: {offset} ms.");
            }
            finally { OffsetWriteInFlight = false; DeviceCommandGate.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or ObjectDisposedException)
        {
            if (!token.IsCancellationRequested && ReferenceEquals(OffsetWriteCts, cancellation))
            {
                OffsetWriteFailed = true;
                Host.SetOffsetState("not confirmed");
                Host.Log($"Device offset write failed: {ex.Message}");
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
        if (client is null || !DeviceControlsSupported || !HasDeviceSlider || HandyDisconnecting) return;
        StrokeWriteCts?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(LifetimeCts.Token);
        StrokeWriteCts = cancellation;
        _ = WriteStrokeAfterDebounceAsync(client, minimum, maximum, cancellation);
    }

    public async Task PollDeviceValuesAsync(Func<Task> poll)
    {
        ArgumentNullException.ThrowIfNull(poll);
        if (DevicePollBusy || Handy is null || !DeviceControlsSupported || HandyDisconnecting || IsClosing)
            return;
        DevicePollBusy = true;
        if (!await DeviceCommandGate.WaitAsync(0))
        {
            DevicePollBusy = false;
            return;
        }

        try { await poll(); }
        finally
        {
            DeviceCommandGate.Release();
            DevicePollBusy = false;
        }
    }

    public async Task PollDeviceValuesAsync(IHandyDevicePollHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (DevicePollBusy || Handy is null || !DeviceControlsSupported || HandyDisconnecting || IsClosing) return;
        DevicePollBusy = true;
        if (!await DeviceCommandGate.WaitAsync(0)) { DevicePollBusy = false; return; }

        var client = Handy;
        var snapshot = host.CapturePollSnapshot();
        var offsetVersion = snapshot.OffsetEditVersion;
        var strokeVersion = snapshot.StrokeEditVersion;
        var endpoint = "hstp/offset";
        try
        {
            var offset = await client.GetOffsetAsync(LifetimeCts.Token);
            if (!IsCurrentPollClient(client)) return;
            PollFailureCounts.Remove(endpoint);
            var mayApplyOffset = DeviceControlLogic.ShouldApplyPolledValue(
                offsetVersion, host.CapturePollSnapshot().OffsetEditVersion,
                OffsetWriteCts is not null || OffsetWriteFailed, OffsetWriteInFlight,
                host.CapturePollSnapshot().OffsetBeingAdjusted);
            var current = host.CapturePollSnapshot();
            var canAdoptOffset = mayApplyOffset
                && (!OffsetInitialReadFailed || offsetVersion == snapshot.OffsetEditVersion);
            if (canAdoptOffset)
            {
                var changed = current.LastDeviceOffset is int previous && previous != offset;
                host.AdoptOffset(offset, changed);
                LastDeviceOffset = offset;
            }
            else if (current.LastDeviceOffset == offset && mayApplyOffset && !OffsetWriteFailed)
            {
                host.MarkOffsetApplied();
            }

            if (HasDeviceSlider && IsCurrentPollClient(client))
            {
                endpoint = "slider/stroke";
                var stroke = await client.GetStrokeAsync(LifetimeCts.Token);
                if (!IsCurrentPollClient(client)) return;
                PollFailureCounts.Remove(endpoint);
                current = host.CapturePollSnapshot();
                var mayApplyStroke = DeviceControlLogic.ShouldApplyPolledValue(
                    strokeVersion, current.StrokeEditVersion,
                    StrokeWriteCts is not null || StrokeWriteFailed, StrokeWriteInFlight,
                    current.StrokeBeingAdjusted);
                var canAdoptStroke = mayApplyStroke
                    && (!StrokeInitialReadFailed || strokeVersion == snapshot.StrokeEditVersion);
                if (canAdoptStroke)
                {
                    var changed = current.LastDeviceStroke is { } previous
                        && (previous.Min != stroke.Min || previous.Max != stroke.Max);
                    host.AdoptStroke(stroke, changed);
                    LastDeviceStroke = stroke;
                    StrokeMinAbsolute = stroke.MinAbsolute;
                    StrokeMaxAbsolute = stroke.MaxAbsolute;
                }
                else if (current.LastDeviceStroke is { } known
                         && known.Min == stroke.Min && known.Max == stroke.Max
                         && mayApplyStroke && !StrokeWriteFailed)
                {
                    host.MarkStrokeApplied();
                }
            }

            DevicePollTick++;
            if (HasDeviceSlider && DevicePollTick % 3 == 0 && IsCurrentPollClient(client))
            {
                endpoint = "slider/state";
                var state = await client.GetSliderStateAsync(LifetimeCts.Token);
                if (!IsCurrentPollClient(client)) return;
                PollFailureCounts.Remove(endpoint);
                var temperature = state.MotorTemperature;
                var band = DeviceControlLogic.GetTemperatureBand(
                    TemperatureBand, temperature, TemperatureHighTrigger ?? 75, TemperatureHysteresis ?? 10);
                TemperatureBand = band;
                host.UpdateTemperature(band, temperature);
            }
        }
        catch (OperationCanceledException) when (LifetimeCts.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (!IsCurrentPollClient(client)) return;
            var failureCount = PollFailureCounts.GetValueOrDefault(endpoint) + 1;
            PollFailureCounts[endpoint] = failureCount;
            host.ReportPollFailure(endpoint, ex, failureCount);
        }
        finally
        {
            DeviceCommandGate.Release();
            DevicePollBusy = false;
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
                Host.ApplyAcceptedStrokeRange(accepted);
                Host.SetStrokeState("applied");
                Host.Log($"Device stroke applied: {accepted.Min:P0}-{accepted.Max:P0} ({accepted.MinAbsolute:F1}-{accepted.MaxAbsolute:F1} mm).");
            }
            finally { StrokeWriteInFlight = false; DeviceCommandGate.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or ObjectDisposedException)
        {
            if (!token.IsCancellationRequested && ReferenceEquals(StrokeWriteCts, cancellation))
            {
                StrokeWriteFailed = true;
                Host.SetStrokeState("not confirmed");
                Host.Log($"Device stroke write failed: {ex.Message}");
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
        State.Changed -= OnStateChanged;
        _views.Clear();
        SyncTimer.Dispose();
        DevicePollTimer.Dispose();
        var offsetWriteCts = Interlocked.Exchange(ref OffsetWriteCts, null);
        var strokeWriteCts = Interlocked.Exchange(ref StrokeWriteCts, null);
        offsetWriteCts?.Cancel();
        strokeWriteCts?.Cancel();
        offsetWriteCts?.Dispose();
        strokeWriteCts?.Dispose();
        LifetimeCts.Cancel();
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
