using System.Diagnostics;
using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.HandySync;

/// <summary>
/// Single-window app: follows an mpv instance's playhead and, when a Handy is
/// connected, drives it via HSSP so the script stays in sync (play/pause/seeks
/// all re-sync; a periodic synctime call corrects drift).
///
/// Script loading / mpv attach and the Handy connection are deliberately
/// independent: the session runs and the waveform tracks playback with no
/// device present, and a Handy can be connected or dropped mid-session.
/// </summary>
public sealed class MainForm : Form, IHandySyncSessionHost, IHandySyncSessionView, IHandyDevicePollHost, IHandyConnectionHost, IHandyDisconnectHost, IHandyPlaybackHost, IHandyShutdownHost
{
    private static readonly TimeSpan DisconnectDrainTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DisconnectStopWaitTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ShutdownSessionTransitionTimeout = TimeSpan.FromSeconds(2);
    private readonly TextBox _connectionKeyBox = new() { PlaceholderText = "Device connection key" };
    private readonly TextBox _mpvPipeBox = new() { PlaceholderText = @"mpv IPC pipe, e.g. \\.\pipe\vrheadtrack" };
    private readonly TextBox _scriptPathBox = new() { ReadOnly = true };
    private readonly DeviceSliderControl _offsetSlider = new() { AccessibleName = "Device offset (milliseconds)", Minimum = -1000, Maximum = 1000, SmallStep = 10, LargeStep = 100 };
    private readonly Label _offsetValue = new() { AutoSize = true, TextAlign = ContentAlignment.MiddleCenter, MinimumSize = new Size(72, 0) };
    private readonly Label _offsetState = new() { AutoSize = true, Text = "not connected" };
    private readonly DeviceSliderControl _strokeSlider = new()
    {
        AccessibleName = "Stroke range (percent)",
        Minimum = 0,
        Maximum = 100,
        IsRange = true,
        Orientation = Orientation.Vertical,
        SmallStep = 1,
        LargeStep = 10,
        Size = new Size(52, 120),
        MinimumSize = new Size(44, 100)
    };
    private readonly Label _strokeValue = new() { AutoSize = true, Text = "0–100 %" };
    private readonly Label _strokeState = new() { AutoSize = true, Text = "not connected" };
    private readonly Label _temperatureValue = new() { AutoSize = true, Text = "Motor -- °C" };
    private readonly ToolTip _deviceToolTip = new();
    private readonly Button _attachMpvButton = new() { Text = "Attach" };
    private readonly Button _detachMpvButton = new() { Text = "Detach", Enabled = false };
    private readonly Button _playVideoButton = new() { Text = "Play", Enabled = false };
    private readonly Button _pauseVideoButton = new() { Text = "Pause", Enabled = false };
    private readonly Button _connectButton = new() { Text = "Connect" };
    private readonly Button _disconnectButton = new() { Text = "Disconnect", Enabled = false };
    private readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
    private readonly Label _status = new() { Text = "Idle", AutoSize = true };
    private readonly ScriptWaveformControl _waveform = new() { Dock = DockStyle.Bottom, Height = 90 };

    private readonly AppSettings _settings;
    private readonly Func<string, HandyApiClient> _createHandyClient;
    private readonly Action<AppSettings> _saveSettings;
    private readonly Action<string> _reportSettingsError;
    private readonly TimeSpan _disconnectDrainTimeout;
    private readonly string? _settingsLoadError;

    private MpvSession? _mpv { get => SessionController.Mpv; set => SessionController.Mpv = value; }
    private System.Windows.Forms.Timer _syncTimer => SessionController.SyncTimer;
    private SemaphoreSlim _sessionTransitionGate => SessionController.SessionTransitionGate;
    private Funscript? _script;
    private bool _hsspReady;
    private bool _mpvAttached;
    private bool _videoTransportPending;
    private string? _mpvTransportFailureStatus;
    private bool _mpvAttachInProgress;
    private bool _mpvDetaching;
    private string? _disconnectCompletionStatus;
    private bool _isClosing { get => SessionController.IsClosing; set => SessionController.IsClosing = value; }
    private bool _allowClose { get => SessionController.AllowClose; set => SessionController.AllowClose = value; }
    private CancellationTokenSource _lifetimeCts => SessionController.LifetimeCts;
    private readonly MinimalModeStateMachine _minimalMode = new();
    private readonly HandySyncSessionState _sessionState = new();
    private HandySyncSessionController? _sessionController;

    public MainForm() : this(AppSettings.Load(), key => new HandyApiClient(key)) { }

    internal bool IsMinimalMode => _minimalMode.IsMinimal;
    internal HandySyncSessionState SessionState => _sessionState;
    internal HandySyncSessionController SessionController =>
        _sessionController ?? throw new InvalidOperationException("The session controller is not initialized.");

    AppSettings IHandySyncSessionHost.Settings => _settings;
    Funscript? IHandySyncSessionHost.Script => _script;
    bool IHandySyncSessionHost.IsClosing => _isClosing;
    CancellationToken IHandySyncSessionHost.LifetimeCancellation => _lifetimeCts.Token;
    void IHandySyncSessionHost.Post(Action callback)
    {
        if (_isClosing || IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(callback); }
        catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
    }
    void IHandySyncSessionHost.SetStatus(string text) => SetStatus(text);
    void IHandySyncSessionHost.Log(string message) => Log(message);
    void IHandySyncSessionHost.SetOffsetState(string text) => _offsetState.Text = text;
    void IHandySyncSessionHost.SetStrokeState(string text) => _strokeState.Text = text;
    void IHandySyncSessionHost.SetPlaybackControls(bool attached, bool canPlay, bool canPause)
    {
        _attachMpvButton.Enabled = !_isClosing && !attached && _mpv is null;
        _detachMpvButton.Enabled = !_isClosing && attached;
        _playVideoButton.Enabled = canPlay;
        _pauseVideoButton.Enabled = canPause;
    }
    void IHandySyncSessionHost.ApplyAcceptedOffset(int milliseconds)
    {
        _offsetSlider.SetValues(milliseconds, 0);
        _settings.DeviceOffsetMs = milliseconds;
        UpdateOffsetLabel();
    }
    void IHandySyncSessionHost.ApplyAcceptedStrokeRange(HandyApiClient.SliderStroke stroke)
    {
        _strokeSlider.SetValues(DeviceControlLogic.FromRelativeStroke(stroke.Min), DeviceControlLogic.FromRelativeStroke(stroke.Max));
        _settings.StrokeMinPercent = _strokeSlider.LowerValue;
        _settings.StrokeMaxPercent = _strokeSlider.UpperValue;
        UpdateStrokeLabel();
    }

    void IHandySyncSessionView.OnSessionStateChanged(HandySyncSessionViewState state)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (!IsDisposed) _status.Text = state.Status;
            });
        }
        catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
    }

    void IHandySyncSessionView.OnSessionLogMessage(string message) => Log(message);

    void IHandyDevicePollHost.EnableDeviceControls(bool hasSlider)
    {
        _offsetSlider.Enabled = true;
        _strokeSlider.Enabled = hasSlider;
    }

    void IHandyDevicePollHost.ShowSliderSettings(HandyApiClient.SliderSettings? settings) =>
        _deviceToolTip.SetToolTip(_strokeSlider, settings is null ? string.Empty :
            $"Physical slider {settings.PhysicalMinMm:F0}-{settings.PhysicalMaxMm:F0} mm, " +
            $"speed {settings.MinSpeedMmPerSecond:F0}-{settings.MaxSpeedMmPerSecond:F0} mm/s.");

    DevicePollSnapshot IHandyDevicePollHost.CapturePollSnapshot() =>
        new(_offsetSlider.IsBeingAdjusted, _strokeSlider.IsBeingAdjusted);

    void IHandyDevicePollHost.AdoptOffset(int value, bool changedExternally)
    {
        _offsetSlider.SetValues(value, 0);
        UpdateOffsetLabel();
        _settings.DeviceOffsetMs = value;
        _offsetState.Text = changedExternally ? "changed by another app" : "applied";
    }

    void IHandyDevicePollHost.AdoptStroke(HandyApiClient.SliderStroke value, bool changedExternally)
    {
        _strokeSlider.SetValues(DeviceControlLogic.FromRelativeStroke(value.Min), DeviceControlLogic.FromRelativeStroke(value.Max));
        _settings.StrokeMinPercent = _strokeSlider.LowerValue;
        _settings.StrokeMaxPercent = _strokeSlider.UpperValue;
        _strokeState.Text = changedExternally ? "changed by another app" : "applied";
        UpdateStrokeLabel();
    }

    void IHandyDevicePollHost.MarkOffsetApplied() => _offsetState.Text = "applied";
    void IHandyDevicePollHost.MarkStrokeApplied() => _strokeState.Text = "applied";
    void IHandyDevicePollHost.MarkOffsetUnknown() => _offsetState.Text = "device values unknown";
    void IHandyDevicePollHost.MarkStrokeUnknown() => _strokeState.Text = "device values unknown";

    void IHandyDevicePollHost.UpdateTemperature(DeviceTemperatureBand band, double? temperature)
    {
        _temperatureValue.Text = temperature is null ? "Motor -- °C (unavailable)" : band switch
        {
            DeviceTemperatureBand.Hot => $"Motor {temperature:F1} °C (High)",
            DeviceTemperatureBand.Warm => $"Motor {temperature:F1} °C (Warm)",
            _ => $"Motor {temperature:F1} °C"
        };
        _temperatureValue.ForeColor = band == DeviceTemperatureBand.Warm ? Color.DarkGoldenrod : SystemColors.ControlText;
        _temperatureValue.BackColor = band == DeviceTemperatureBand.Hot ? Color.MistyRose : SystemColors.Control;
    }

    void IHandyDevicePollHost.ReportPollFailure(string endpoint, Exception error, int failureCount)
    {
        if (failureCount == 1) Log($"Device value polling failed: {endpoint}: {error.Message}");
    }
    void IHandyDevicePollHost.Log(string message) => Log(message);

    string IHandyConnectionHost.ConnectionKey => _connectionKeyBox.Text.Trim();
    AppSettings IHandyConnectionHost.Settings => _settings;
    Funscript? IHandyConnectionHost.Script => _script;
    long IHandyConnectionHost.ScriptVersion => SessionController.ScriptVersion;
    bool IHandyConnectionHost.IsClosing => _isClosing;
    CancellationToken IHandyConnectionHost.LifetimeCancellation => _lifetimeCts.Token;
    HandyApiClient IHandyConnectionHost.CreateHandyClient(string connectionKey) => _createHandyClient(connectionKey);
    void IHandyConnectionHost.SetConnectionStatus(string status) => SetStatus(status);
    void IHandyConnectionHost.SetConnectionControls(bool canConnect, bool canDisconnect)
    {
        _connectButton.Enabled = canConnect && !_isClosing;
        _disconnectButton.Enabled = canDisconnect && !_isClosing;
    }
    void IHandyConnectionHost.SetHandyReady(bool ready)
    {
        _hsspReady = ready;
        PublishSessionState();
    }
    void IHandyConnectionHost.SetDeviceControlsSupported(bool supported, string stateText)
    {
        if (!supported)
        {
            _offsetSlider.Enabled = false;
            _strokeSlider.Enabled = false;
            _offsetState.Text = stateText;
            _strokeState.Text = stateText;
        }
    }
    void IHandyConnectionHost.ReportConnectionFailure(string status) => SetStatus(status);
    void IHandyConnectionHost.Log(string message) => Log(message);

    void IHandyDisconnectHost.SetDisconnectingState()
    {
        _hsspReady = false;
        _connectButton.Enabled = false;
        _disconnectButton.Enabled = false;
    }
    void IHandyDisconnectHost.SetDisconnectCompletedState(string status) => CompleteDisconnectUiState(teardownPending: false);
    void IHandyDisconnectHost.SetDisconnectPendingState() => CompleteDisconnectUiState(teardownPending: true);
    void IHandyDisconnectHost.ReportDisconnectFailure(Exception error) => LogStopFailure(error);
    bool IHandyShutdownHost.IsShutdownRequested => _isClosing;
    void IHandyShutdownHost.SetShutdownStartedState() => _isClosing = true;
    void IHandyShutdownHost.SetShutdownPendingState() => Log("Shutdown is waiting for in-flight session work to finish.");
    void IHandyShutdownHost.ReportShutdownFailure(Exception error) => Log($"Shutdown cleanup failed: {error.Message}");
    void IHandyShutdownHost.SetShutdownCompletedState() { }

    void IHandyPlaybackHost.SetPlaybackAttached(bool attached) => _mpvAttached = attached;
    string IHandyPlaybackHost.MpvPipe => _mpvPipeBox.Text.Trim();
    bool IHandyPlaybackHost.HasScript => _script is not null;
    bool IHandyPlaybackHost.IsPlaybackClosing => _isClosing;
    void IHandyPlaybackHost.SetMpvAttachInProgress(bool inProgress) => _mpvAttachInProgress = inProgress;
    void IHandyPlaybackHost.SetMpvSessionAttached(bool attached, bool paused)
    {
        _mpvAttached = attached;
        SetStatus(paused ? "Video attached (paused)" : _hsspReady ? "Playing" : "Video playing (Handy not ready)");
    }
    void IHandyPlaybackHost.SetMpvSessionDisconnected() => _mpvAttached = false;
    void IHandyPlaybackHost.SetMpvDetaching(bool detaching) => _mpvDetaching = detaching;
    bool IHandyPlaybackHost.PlaybackReady => _hsspReady;
    void IHandyPlaybackHost.SetPlaybackReady(bool ready) => _hsspReady = ready;
    void IHandyPlaybackHost.SetPlaybackPosition(double seconds) => _waveform.SetPlayhead(seconds);
    void IHandyPlaybackHost.SetPlaybackDuration(double seconds) => _waveform.SetMediaDuration(seconds);
    void IHandyPlaybackHost.SetPlaybackSpeed(double? speed) => SetStatus(speed is double value ? $"Playing ({value:0.##}x)" : "Player rate unknown");
    void IHandyPlaybackHost.SetPlaybackFailure(string status) => SetStatus(status);
    long IHandyPlaybackHost.DeviceTimeMs(double positionSeconds) => DeviceTimeMs(positionSeconds);
    long IHandyPlaybackHost.EstimatedServerTimeMs() => EstimatedServerTimeMs();
    string? IHandyPlaybackHost.ConsumePlaybackFailureStatus() => Interlocked.Exchange(ref _mpvTransportFailureStatus, null);
    Task IHandyPlaybackHost.StopPlaybackDeviceAsync(HandyApiClient client) => StopPlaybackDeviceAsync(client);
    Task IHandyPlaybackHost.RestorePlaybackScriptAsync(HandyApiClient client) => SessionController.EnsureCurrentScriptInstalledAsync(this, client);
    private async Task StopPlaybackDeviceAsync(HandyApiClient client)
    {
        await SessionController.DeviceCommandGate.WaitAsync(_lifetimeCts.Token);
        try
        {
            if (ReferenceEquals(SessionController.Handy, client))
                await client.HsspStopAsync(CancellationToken.None);
        }
        finally
        {
            SessionController.ReleaseDeviceCommandGate(client);
        }
    }
    Task IHandyPlaybackHost.OnMpvPauseChangedAsync(MpvSession session, bool paused) => OnMpvPauseChangedAsync(session, paused);
    void IHandyPlaybackHost.OnMpvPositionChanged(MpvSession session, double seconds) => _ = OnMpvPositionChangedAsync(session, seconds);
    void IHandyPlaybackHost.OnMpvDurationChanged(MpvSession session, double seconds) => OnMpvDurationChanged(session, seconds);
    void IHandyPlaybackHost.OnMpvSpeedChanged(MpvSession session) => OnMpvSpeedChanged(session);
    void IHandyPlaybackHost.OnMpvDisconnected(MpvSession session) => OnMpvDisconnected(session);
    Task IHandyPlaybackHost.DetachMpvAsync() => DetachMpvAsync();
    void IHandyPlaybackHost.SetPlaybackControls(bool canAttach, bool canDetach, bool canPlay, bool canPause)
    {
        _attachMpvButton.Enabled = canAttach && !_isClosing;
        _detachMpvButton.Enabled = canDetach && !_isClosing;
        _playVideoButton.Enabled = canPlay;
        _pauseVideoButton.Enabled = canPause;
    }
    void IHandyPlaybackHost.Log(string message) => Log(message);

    internal bool EnterMinimalMode()
    {
        if (_isClosing || IsDisposed) return false;
        if (!_minimalMode.Enter(new MinimalModeSnapshot(Bounds, WindowState, TopMost, ContainsFocus)))
            return false;

        TopMost = true;
        return true;
    }

    internal bool ExitMinimalMode()
    {
        if (!_minimalMode.Exit(out var snapshot)) return false;
        RestoreWindowSnapshot(snapshot);
        return true;
    }

    private void RestoreWindowSnapshot(MinimalModeSnapshot snapshot)
    {
        TopMost = snapshot.TopMost;
        if (snapshot.WindowState != FormWindowState.Minimized)
            Bounds = snapshot.Bounds;
        WindowState = snapshot.WindowState;
        if (snapshot.HadFocus && CanFocus) Focus();
    }

    internal MainForm(AppSettings settings, Func<string, HandyApiClient> createHandyClient,
        Action<AppSettings>? saveSettings = null, Action<string>? reportSettingsError = null,
        TimeSpan? disconnectDrainTimeout = null, string? settingsLoadError = null)
    {
        _settings = settings;
        _createHandyClient = createHandyClient;
        _saveSettings = saveSettings ?? (value => value.Save());
        _reportSettingsError = reportSettingsError ?? (message => ReportSettingsErrorInline(message));
        _disconnectDrainTimeout = disconnectDrainTimeout ?? DisconnectDrainTimeout;
        _settingsLoadError = settingsLoadError;
        _sessionController = new HandySyncSessionController(
            this,
            _sessionState,
            AttachMpvAsync,
            () => DetachMpvAsync(),
            async () => { await ConnectHandyAsync(); return SessionController.Handy is not null; },
            DisconnectHandyAsync,
            SetVideoPausedAsync);
        _sessionController.AttachView(this);
        _sessionController.AttachPlaybackHost((IHandyPlaybackHost)this);
        _waveform.ConfigureSpeedColoring(
            _settings.SpeedColoringEnabled,
            _settings.SpeedScaleMode,
            _settings.ManualSpeedMinimumPpS,
            _settings.ManualSpeedMaximumPpS);
        Text = "ScriptSyncPilot – Handy Sync";
        Width = 720;
        Height = 560;

        _connectionKeyBox.Text = _settings.GetFirstConnectionKey() ?? _settings.ConnectionKey;
        if (_settings.RequiresKeyReentry || _settingsLoadError is not null)
            Shown += (_, _) =>
            {
                if (_settingsLoadError is not null)
                {
                    Log($"Settings could not be loaded. Existing settings were not changed. {_settingsLoadError}");
                    SetStatus("Settings not loaded; see log");
                }
                else
                {
                    Log("Please re-enter your Handy connection key. Legacy plaintext keys are no longer loaded; the key will be protected when settings are saved.");
                    SetStatus("Connection key required");
                }
            };
        _mpvPipeBox.Text = _settings.MpvIpcPipe;
        _scriptPathBox.Text = _settings.LastScriptPath;
        if (_scriptPathBox.Text.Length > 0 && File.Exists(_scriptPathBox.Text))
            LoadScript(_scriptPathBox.Text);
        _offsetSlider.SetValues(Math.Clamp(_settings.DeviceOffsetMs, _offsetSlider.Minimum, _offsetSlider.Maximum), 0);
        var (strokeMin, strokeMax) = DeviceControlLogic.NormalizeStrokeRange(
            _settings.StrokeMinPercent, _settings.StrokeMaxPercent);
        _strokeSlider.SetValues(strokeMin, strokeMax);
        UpdateOffsetLabel();
        UpdateStrokeLabel();

        var browseScript = new Button { Text = "Browse…" };
        browseScript.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "Funscript|*.funscript;*.json|All files|*.*" };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                LoadScript(dlg.FileName);
            }
        };
        var speedColorsButton = new Button { Text = "Speed colors…", AutoSize = true };
        speedColorsButton.Click += (_, _) => ShowSpeedColorPreferences();

        var layout = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, AutoSize = true, Padding = new Padding(8) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        void AddRow(string label, Control field, Control? extra = null)
        {
            var row = layout.RowCount++;
            layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 3) }, 0, row);
            field.Dock = DockStyle.Fill;
            layout.Controls.Add(field, 1, row);
            if (extra != null) layout.Controls.Add(extra, 2, row);
        }

        AddRow("Connection key", _connectionKeyBox);
        AddRow("mpv IPC pipe", _mpvPipeBox);
        AddRow("Funscript", _scriptPathBox, browseScript);
        var offsetInfo = new FlowLayoutPanel { AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.LeftToRight, Anchor = AnchorStyles.Left };
        offsetInfo.Controls.Add(_offsetValue);
        offsetInfo.Controls.Add(_offsetState);
        AddRow("Offset (ms)", _offsetSlider, offsetInfo);

        var strokeInfo = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, FlowDirection = FlowDirection.LeftToRight, AutoSize = true };
        strokeInfo.Controls.Add(_strokeSlider);
        var strokeLabels = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Left };
        strokeLabels.Controls.Add(_strokeValue);
        strokeLabels.Controls.Add(_strokeState);
        strokeInfo.Controls.Add(strokeLabels);
        AddRow("Stroke range", strokeInfo, _temperatureValue);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), WrapContents = true };
        buttons.Controls.Add(new Label { Text = "Video", AutoSize = true, Margin = new Padding(4, 8, 2, 3) });
        buttons.Controls.Add(_attachMpvButton);
        buttons.Controls.Add(_detachMpvButton);
        buttons.Controls.Add(_playVideoButton);
        buttons.Controls.Add(_pauseVideoButton);
        buttons.Controls.Add(new Label { Text = "Handy", AutoSize = true, Margin = new Padding(12, 8, 2, 3) });
        buttons.Controls.Add(_connectButton);
        buttons.Controls.Add(_disconnectButton);
        buttons.Controls.Add(speedColorsButton);
        buttons.Controls.Add(_status);

        Controls.Add(_log);
        Controls.Add(_waveform);
        Controls.Add(buttons);
        Controls.Add(layout);

        _attachMpvButton.Click += async (_, _) => await SessionController.AttachMpvAsync((IHandyPlaybackHost)this);
        _detachMpvButton.Click += async (_, _) => await SessionController.DetachMpvAsync((IHandyPlaybackHost)this);
        _playVideoButton.Click += async (_, _) => await SessionController.SetVideoPausedAsync((IHandyPlaybackHost)this, false);
        _pauseVideoButton.Click += async (_, _) => await SessionController.SetVideoPausedAsync((IHandyPlaybackHost)this, true);
        _connectButton.Click += async (_, _) => await SessionController.ConnectHandyAsync();
        _disconnectButton.Click += async (_, _) => await SessionController.DisconnectHandyAsync();
        _waveform.SeekRequested += OnWaveformSeekRequested;
        _offsetSlider.ValuesChanged += (_, _) =>
        {
            UpdateOffsetLabel();
            _settings.DeviceOffsetMs = _offsetSlider.LowerValue;
            _offsetState.Text = SessionController.Handy is null ? "not connected" : "pending";
            SessionController.SetOffset(_offsetSlider.LowerValue);
        };
        _strokeSlider.ValuesChanged += (_, _) =>
        {
            SessionController.SetStrokeRange(_strokeSlider.LowerValue, _strokeSlider.UpperValue);
            UpdateStrokeLabel();
            _settings.StrokeMinPercent = _strokeSlider.LowerValue;
            _settings.StrokeMaxPercent = _strokeSlider.UpperValue;
            _strokeState.Text = SessionController.Handy is null ? "not connected" : "pending";
        };
        SessionController.DevicePollTimer.Tick += async (_, _) => await SessionController.PollDeviceValuesAsync(this);
        Activated += async (_, _) => await SessionController.PollDeviceValuesAsync(this);

        FormClosing += async (_, e) =>
        {
            if (_allowClose) return;
            e.Cancel = true;
            _minimalMode.Reset(out var ignoredMinimalModeSnapshot);
            if (_isClosing) return;
            _isClosing = true;

            _settings.ConnectionKey = _connectionKeyBox.Text;
            _settings.MpvIpcPipe = _mpvPipeBox.Text;
            _settings.LastScriptPath = _scriptPathBox.Text;
            _settings.DeviceOffsetMs = _offsetSlider.LowerValue;
            _settings.StrokeMinPercent = _strokeSlider.LowerValue;
            _settings.StrokeMaxPercent = _strokeSlider.UpperValue;
            _settings.SpeedColoringEnabled = _waveform.SpeedColoringEnabled;
            _settings.SpeedScaleMode = _waveform.SpeedScaleMode;
            _settings.ManualSpeedMinimumPpS = _waveform.ManualSpeedRange.Minimum;
            _settings.ManualSpeedMaximumPpS = _waveform.ManualSpeedRange.Maximum;
            if (_settingsLoadError is null)
            {
                try
                {
                    _saveSettings(_settings);
                }
                catch (SettingsException ex)
                {
                    _isClosing = false;
                    _reportSettingsError($"Settings not saved: {ex.Message}");
                    return;
                }
            }
            else Log("Settings were not saved because the existing settings could not be loaded.");

            try
            {
                await SessionController.ShutdownAsync(
                    (IHandyShutdownHost)this,
                    (IHandyPlaybackHost)this,
                    (IHandyDisconnectHost)this,
                    ShutdownSessionTransitionTimeout,
                    _disconnectDrainTimeout,
                    DisconnectStopWaitTimeout);
            }
            catch (Exception)
            {
                Log("Session shutdown cleanup failed; closing the application.");
            }
            finally
            {
                _allowClose = true;
                Close();
            }
        };
        FormClosed += (_, _) => _sessionController.Dispose();
    }

    private async Task DetachMpvForShutdownAsync()
    {
        var gateAcquired = false;
        try
        {
            gateAcquired = await _sessionTransitionGate.WaitAsync(ShutdownSessionTransitionTimeout);
            if (!gateAcquired)
            {
                Log("mpv transition did not finish before the shutdown deadline; continuing Handy cleanup.");
                return;
            }

            await DetachMpvCoreAsync(stopDevice: false);
        }
        finally
        {
            if (gateAcquired) _sessionTransitionGate.Release();
        }
    }

    private void Log(string message)
    {
        AppLog.Write(message);
        if (_isClosing || IsDisposed || !IsHandleCreated) return;

        try
        {
            BeginInvoke(() =>
            {
                if (!_isClosing && !IsDisposed && IsHandleCreated && !_log.IsDisposed)
                    _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
            });
        }
        catch (InvalidOperationException)
        {
            // The handle can be destroyed after the checks above while deferred cleanup is logging.
        }
    }

    private void ShowSpeedColorPreferences()
    {
        using var dialog = new SpeedColorPreferencesDialog(
            _waveform.SpeedColoringEnabled,
            _waveform.SpeedScaleMode,
            _waveform.ManualSpeedRange,
            _waveform.FittedSpeedRange,
            _script?.Actions ?? [],
            _script is not null);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        _settings.SpeedColoringEnabled = dialog.ColoringEnabled;
        _settings.SpeedScaleMode = dialog.ScaleMode;
        _settings.ManualSpeedMinimumPpS = dialog.ManualMinimum;
        _settings.ManualSpeedMaximumPpS = dialog.ManualMaximum;
        _waveform.ConfigureSpeedColoring(
            dialog.ColoringEnabled,
            dialog.ScaleMode,
            dialog.ManualMinimum,
            dialog.ManualMaximum);
    }

    private void SetStatus(string text)
    {
        if (_isClosing || IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (!_isClosing && !IsDisposed)
                {
                    _status.Text = text;
                    PublishSessionState(text);
                }
            });
        }
        catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
    }

    private void PublishSessionState(string? status = null)
    {
        _sessionState.Publish(new HandySyncSessionViewState(
            _mpvAttached && _mpv is not null,
            SessionController.Handy is not null && !SessionController.HandyDisconnecting,
            _mpvAttached && _mpv is { IsPaused: false },
            _isClosing,
            status ?? _status.Text));
    }

    private void ReportSettingsErrorInline(string message)
    {
        Log(message);
        SetStatus("Settings not saved; see log");
    }

    private bool ShutdownStarted => _lifetimeCts.IsCancellationRequested;

    // A transition that outlived the shutdown deadline must release mpv without touching the closed form.
    private void ReleaseMpvAfterShutdown()
    {
        _syncTimer.Stop();
        _hsspReady = false;
        _mpvAttached = false;
        _videoTransportPending = false;
        var session = _mpv;
        _mpv = null;
        session?.Dispose();
    }

    private void LoadScript(string path)
    {
        Funscript script;
        try
        {
            script = Funscript.Load(path);
            if (script.Actions.Count == 0)
                throw new InvalidDataException("Funscript contains no actions.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log("Could not load script. Check that the file is accessible and contains valid funscript data.");
            return;
        }

        _script = script;
        SessionController.ScriptVersion++;
        _scriptPathBox.Text = path;
        _waveform.SetScript(_script);
        Log($"Loaded funscript with {_script.Actions.Count} actions.");

        // The device keeps whatever hssp/setup last gave it, so a script swap has to be pushed or it plays the old one.
        if (_hsspReady) _ = ReSetupScriptAsync();
    }

    private async Task ReSetupScriptAsync()
    {
        var client = SessionController.Handy;
        if (client is null || _script is null) return;

        _hsspReady = false;
        try
        {
            await SessionController.EnsureCurrentScriptInstalledAsync(this, client);
            if (!SessionController.IsCurrentHandyClient(client) || _script is null) return;

            _hsspReady = true;
            if (_mpv is { IsPaused: false } session) await OnMpvPauseChangedAsync(session, false);
        }
        catch (Exception ex) when (ex is HandyApiException or IOException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            if (!ReferenceEquals(SessionController.Handy, client)) return;
            Log($"Could not push new script to device: {ex.Message}");
            await DisconnectHandyAsync();
        }
    }

    internal static bool ShouldStopOnDisconnect(HandyApiClient? installedClient, HandyApiClient client) =>
        ReferenceEquals(installedClient, client);

    internal static bool ShouldStopBeforeHsspSetup(HandyApiClient? installedClient, HandyApiClient client) =>
        ReferenceEquals(installedClient, client);

    /// <summary>Attaches to mpv and follows its playhead. Does not require a Handy.</summary>
    private async Task AttachMpvAsync()
    {
        if (_mpv is not null || _mpvAttachInProgress) return;
        if (_script is null)
        {
            Log("Cannot attach to mpv: load a funscript first.");
            SetStatus("Funscript required");
            return;
        }
        _mpvAttachInProgress = true;
        _mpvTransportFailureStatus = null;
        UpdateVideoTransportButtons(null);
        await _sessionTransitionGate.WaitAsync();
        try
        {
            SetStatus("Attaching to mpv video…");
            var session = new MpvSession();
            _lastKnownPos = session.PositionSeconds;
            _sincePosUpdate.Restart();
            _mpv = session;
            session.PauseChanged += paused => _ = OnMpvPauseChangedAsync(session, paused);
            session.PositionChanged += pos => _ = OnMpvPositionChangedAsync(session, pos);
            session.DurationChanged += seconds => OnMpvDurationChanged(session, seconds);
            session.SpeedChanged += _ => OnMpvSpeedChanged(session);
            session.Disconnected += () => OnMpvDisconnected(session);
            await session.AttachAsync(_mpvPipeBox.Text.Trim(), _lifetimeCts.Token);
            if (ShutdownStarted) return;
            Log("Attached to mpv IPC pipe.");

            _mpvAttached = true;
            _syncTimer.Start();
            UpdateVideoTransportButtons(session);
            SetStatus(session.IsPaused ? "Video attached (paused)" : _hsspReady ? "Playing" : "Video playing (Handy not ready)");

            if (_hsspReady && !session.IsPaused)
                await OnMpvPauseChangedAsync(session, false);
        }
        catch (Exception ex) when (ex is IOException or TaskCanceledException or ArgumentException)
        {
            if (ShutdownStarted) return;
            Log("Could not attach to mpv; check that it is running and the configured IPC pipe is available.");
            await DetachMpvCoreAsync();
            SetStatus("mpv attach failed; see log");
        }
        finally
        {
            if (ShutdownStarted) ReleaseMpvAfterShutdown();
            _sessionTransitionGate.Release();
            _mpvAttachInProgress = false;
            UpdateVideoTransportButtons(_mpv);
        }
    }

    /// <summary>Connects the device and prepares HSSP. Independent of whether a session is running.</summary>
    private async Task ConnectHandyAsync()
    {
        if (SessionController.HandyDisconnecting) return;

        _connectButton.Enabled = false;
        HandyApiClient? connectingClient = null;
        try
        {
            SetStatus("Connecting to Handy…");
            if (!SessionController.TryCreateHandyClient(this, out var client) || client is null)
                return;
            connectingClient = client;
            var failure = await SessionController.PrepareDeviceAsync(this, this, client);
            if (!SessionController.IsCurrentHandyClient(client)) return;
            if (failure is not null)
            {
                _disconnectCompletionStatus = failure;
                await DisconnectHandyAsync();
                return;
            }
            if (_script is null) return;

            _hsspReady = true;
            _disconnectButton.Enabled = true;
            SetStatus(_mpv is null ? "Handy ready" : "Playing");

            if (_mpv is { IsPaused: false } session)
                await OnMpvPauseChangedAsync(session, false);
        }
        catch (Exception ex) when (ex is HandyApiException or IOException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            if (SessionController.HandyDisconnecting || connectingClient is not null && !ReferenceEquals(SessionController.Handy, connectingClient)) return;
            var connectFailureStatus = SessionController.ReportConnectionFailure(this, ex);
            _disconnectCompletionStatus = connectFailureStatus;
            await DisconnectHandyAsync();
            SetStatus(connectFailureStatus);
        }
        finally
        {
            _connectButton.Enabled = !_hsspReady && !SessionController.HandyDisconnecting && !_isClosing;
        }
    }

    private static bool IsRequestTimeout(Exception ex) =>
        ex is HandyApiTimeoutException;

    private Task DisconnectHandyAsync() =>
        SessionController.DisconnectDeviceAsync(this, _disconnectDrainTimeout, DisconnectStopWaitTimeout);

    private void LogStopFailure(Exception ex)
    {
        if (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
            Log($"Could not stop Handy playback: {ex.Message}");
        else
            Log("Could not stop Handy playback: request failed; device state is unknown.");
    }

    private void CompleteDisconnectUiState(bool teardownPending)
    {
        if (IsDisposed || _isClosing) return;
        if (InvokeRequired)
        {
            ((IHandySyncSessionHost)this).Post(() => CompleteDisconnectUiState(teardownPending));
            return;
        }
        _offsetState.Text = "not connected";
        _strokeState.Text = "not connected";
        _offsetSlider.Enabled = true;
        _strokeSlider.Enabled = true;
        UpdateStrokeLabel();
        _deviceToolTip.SetToolTip(_strokeSlider, string.Empty);
        _temperatureValue.Text = "Motor -- °C";
        _temperatureValue.ForeColor = SystemColors.ControlText;
        _temperatureValue.BackColor = SystemColors.Control;
        if (!_isClosing && !teardownPending) _connectButton.Enabled = true;
        if (teardownPending)
        {
            SetStatus(_disconnectCompletionStatus ?? "Disconnect pending; waiting for in-flight request");
            return;
        }
        var completionStatus = _disconnectCompletionStatus;
        _disconnectCompletionStatus = null;
        SetStatus(completionStatus ?? (_mpv is null ? "Idle" : "Playing (no Handy)"));
    }

    private void OnMpvDurationChanged(MpvSession session, double seconds)
    {
        if (!ReferenceEquals(_mpv, session) || IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            if (!ReferenceEquals(_mpv, session)) return;
            _waveform.SetMediaDuration(seconds);
        });
    }

    private void OnMpvDisconnected(MpvSession disconnectedSession)
    {
        if (ShutdownStarted || IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (ReferenceEquals(_mpv, disconnectedSession)) _ = DetachMpvAsync();
            });
        }
        catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
    }

    private void OnWaveformSeekRequested(double seconds)
    {
        if (_mpv is null) return;
        _ = SeekMpvAsync(seconds);
    }

    private async Task SeekMpvAsync(double seconds)
    {
        try
        {
            await _mpv!.SeekAsync(seconds, _lifetimeCts.Token);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TaskCanceledException)
        {
            Log("Could not seek mpv video; check that the player is still attached.");
        }
    }

    private long EstimatedServerTimeMs() =>
        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + SessionController.ClockOffsetMs;
    private long DeviceTimeMs(double mpvPositionSeconds) => (long)(mpvPositionSeconds * 1000);

    private void UpdateOffsetLabel() => _offsetValue.Text = $"{_offsetSlider.LowerValue:+#;-#;0} ms";

    private void UpdateStrokeLabel() => _strokeValue.Text = SessionController.StrokeMinAbsolute is double minMm && SessionController.StrokeMaxAbsolute is double maxMm
        ? $"{_strokeSlider.LowerValue}-{_strokeSlider.UpperValue} % ({minMm:F1}-{maxMm:F1} mm)"
        : $"{_strokeSlider.LowerValue}-{_strokeSlider.UpperValue} %";

    private double _lastKnownPos;
    private readonly Stopwatch _sincePosUpdate = Stopwatch.StartNew();
    private long _playbackCommandGeneration;

    private async Task OnMpvPositionChangedAsync(MpvSession session, double pos)
    {
        if (!ReferenceEquals(_mpv, session)) return;

        if (!IsDisposed && IsHandleCreated)
            BeginInvoke(() =>
            {
                if (ReferenceEquals(_mpv, session)) _waveform.SetPlayhead(pos);
            });

        var expected = _lastKnownPos + (session.IsPaused ? 0 : _sincePosUpdate.Elapsed.TotalSeconds * (session.Speed ?? 1.0));
        var isSeek = Math.Abs(pos - expected) > 0.75;
        _lastKnownPos = pos;
        _sincePosUpdate.Restart();

        var client = SessionController.Handy;
        if (!_hsspReady || client is null || session.Speed != 1.0) return;

        if (isSeek && _mpv is { IsPaused: false })
        {
            var commandGeneration = Interlocked.Increment(ref _playbackCommandGeneration);
            try
            {
                await SessionController.DeviceCommandGate.WaitAsync(_lifetimeCts.Token);
                try
                {
                    if (!IsCurrentPlaybackContext(session, client)
                        || session.IsPaused || session.Speed != 1.0) return;
                    await client.HsspPlayAsync(DeviceTimeMs(pos), EstimatedServerTimeMs(), ct: _lifetimeCts.Token);
                }
                finally
                {
                    SessionController.ReleaseDeviceCommandGate(client);
                }

                if (!IsCurrentPlaybackContext(session, client)) return;
                Log($"Seek detected, resynced at {pos:F1}s.");
            }
            catch (Exception ex) when (ex is HandyApiException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
            {
                HandlePlaybackCommandFailure(session, client, "Resync failed", ex, commandGeneration);
            }
        }
    }

    private void OnMpvSpeedChanged(MpvSession session)
    {
        if (_isClosing || IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(async () =>
            {
                if (_isClosing || !ReferenceEquals(_mpv, session)) return;
                await OnMpvPauseChangedAsync(session, session.IsPaused);
            });
        }
        catch (InvalidOperationException) when (_isClosing || IsDisposed || !IsHandleCreated)
        {
        }
    }

    private async Task SetVideoPausedAsync(bool paused)
    {
        var session = _mpv;
        if (!_mpvAttached || session is null || session.IsPaused == paused || _videoTransportPending) return;

        _videoTransportPending = true;
        UpdateVideoTransportButtons(session);
        try
        {
            await session.SetPauseAsync(paused, _lifetimeCts.Token);
            var wait = Stopwatch.StartNew();
            while (ReferenceEquals(_mpv, session) && session.IsPaused != paused && wait.Elapsed < TimeSpan.FromSeconds(2))
                await Task.Delay(25, _lifetimeCts.Token);

            if (ReferenceEquals(_mpv, session) && session.IsPaused != paused)
                Log($"mpv did not confirm video {(paused ? "pause" : "play")}.");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TaskCanceledException)
        {
            var action = paused ? "pause" : "play";
            Log($"Could not {action} mpv video; the player may have disconnected.");
            _mpvTransportFailureStatus = $"mpv {action} failed; player state may be unknown";
            SetStatus(_mpvTransportFailureStatus);
        }
        finally
        {
            _videoTransportPending = false;
            UpdateVideoTransportButtons(session);
        }
    }

    private void UpdateVideoTransportButtons(MpvSession? session)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => UpdateVideoTransportButtons(session)); }
            catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
            return;
        }

        var attached = _mpvAttached && session is not null && ReferenceEquals(_mpv, session);
        _attachMpvButton.Enabled = !_isClosing && !_mpvAttachInProgress && !attached && _mpv is null;
        _detachMpvButton.Enabled = !_isClosing && !_mpvDetaching && attached;
        _playVideoButton.Enabled = attached && !_videoTransportPending && session!.IsPaused;
        _pauseVideoButton.Enabled = attached && !_videoTransportPending && !session!.IsPaused;
        PublishSessionState();
    }

    private async Task OnMpvPauseChangedAsync(MpvSession session, bool paused)
    {
        if (!ReferenceEquals(_mpv, session)) return;
        _videoTransportPending = false;
        UpdateVideoTransportButtons(session);
        var client = SessionController.Handy;
        if (!_hsspReady || client is null)
        {
            SetStatus(session.IsPaused ? "Video paused (Handy not ready)" : "Video playing (Handy not ready)");
            return;
        }

        var commandGeneration = Interlocked.Increment(ref _playbackCommandGeneration);
        try
        {
            await SessionController.DeviceCommandGate.WaitAsync(_lifetimeCts.Token);
            try
            {
                if (!IsCurrentPlaybackContext(session, client)) return;

                if (session.Speed != 1.0)
                {
                    await client.HsspStopAsync(_lifetimeCts.Token);
                    if (!IsCurrentPlaybackContext(session, client)) return;
                    Log("Device synchronization suspended: mpv playback speed must be confirmed at 1x. Restore 1x to resume.");
                    SetStatus("Sync suspended: requires 1x playback");
                }
                else if (session.IsPaused)
                {
                    await client.HsspStopAsync(_lifetimeCts.Token);
                    if (!IsCurrentPlaybackContext(session, client)) return;
                    Log("Playback paused; device stopped.");
                    SetStatus("Paused");
                }
                else
                {
                    await client.HsspPlayAsync(DeviceTimeMs(session.PositionSeconds), EstimatedServerTimeMs(), ct: _lifetimeCts.Token);
                    if (!IsCurrentPlaybackContext(session, client)) return;
                    Log("Playback resumed; device started.");
                    SetStatus("Playing");
                }
            }
            finally
            {
                SessionController.ReleaseDeviceCommandGate(client);
            }
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            if (HandlePlaybackCommandFailure(session, client, "Play/stop failed", ex, commandGeneration) && !IsRequestTimeout(ex)
                && session.Speed != 1.0)
                SetStatus("Device stop failed: pause mpv and disconnect Handy");
        }
    }

    private bool IsCurrentPlaybackContext(MpvSession session, HandyApiClient client) =>
        ReferenceEquals(_mpv, session) && _hsspReady && ReferenceEquals(SessionController.Handy, client);

    // Late failures from a replaced mpv session or Handy client must not alter or report on the current target.
    private bool HandlePlaybackCommandFailure(MpvSession session, HandyApiClient client, string prefix, Exception ex)
        => HandlePlaybackCommandFailure(session, client, prefix, ex, Volatile.Read(ref _playbackCommandGeneration));

    private bool HandlePlaybackCommandFailure(MpvSession session, HandyApiClient client, string prefix, Exception ex, long commandGeneration)
    {
        if (!ReferenceEquals(_mpv, session) || !ReferenceEquals(SessionController.Handy, client)
            || commandGeneration != Volatile.Read(ref _playbackCommandGeneration)) return false;
        if (ex is HandyApiRequestCanceledException { IsLifecycleCancellation: true }
            || (_lifetimeCts.IsCancellationRequested && ex is OperationCanceledException and not HandyApiTimeoutException))
            return false;

        Log($"{prefix}: {ex.Message}");
        _hsspReady = false;
        _syncTimer.Stop();
        if (IsRequestTimeout(ex))
        {
            SetStatus("Handy request timed out; device state is unknown");
        }
        else if (ex is HandyApiRequestCanceledException)
        {
            SetStatus("Handy command canceled; device state is unknown");
        }
        else
        {
            SetStatus("Handy command failed; device state is unknown");
        }
        return true;
    }

    private async Task OnSyncTickAsync()
    {
        var client = SessionController.Handy;
        var session = _mpv;
        if (!_hsspReady || client is null || session is not { IsPaused: false, Speed: 1.0 }) return;
        var commandGeneration = Interlocked.Increment(ref _playbackCommandGeneration);
        try
        {
            await SessionController.DeviceCommandGate.WaitAsync(_lifetimeCts.Token);
            try
            {
                if (!IsCurrentPlaybackContext(session, client)
                    || session.IsPaused || session.Speed != 1.0) return;
                await client.HsspSyncTimeAsync(DeviceTimeMs(session.PositionSeconds), EstimatedServerTimeMs(), ct: _lifetimeCts.Token);
            }
            finally
            {
                SessionController.ReleaseDeviceCommandGate(client);
            }
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            HandlePlaybackCommandFailure(session, client, "Drift correction failed", ex, commandGeneration);
        }
    }

    // Detaches from mpv; the Handy connection outlives it so a new attachment can reuse the HSSP setup.
    private async Task DetachMpvAsync(bool stopDevice = true)
    {
        if (_mpvDetaching) return;
        _mpvDetaching = true;
        UpdateVideoTransportButtons(_mpv);
        await _sessionTransitionGate.WaitAsync();
        try
        {
            if (ShutdownStarted) ReleaseMpvAfterShutdown();
            else await DetachMpvCoreAsync(stopDevice);
        }
        finally
        {
            _sessionTransitionGate.Release();
            _mpvDetaching = false;
            UpdateVideoTransportButtons(_mpv);
        }
    }

    private async Task DetachMpvCoreAsync(bool stopDevice = true)
    {
        _syncTimer.Stop();
        var client = SessionController.Handy;
        _hsspReady = false;
        _mpvAttached = false;
        _videoTransportPending = false;
        _mpv?.Dispose();
        _mpv = null;
        UpdateVideoTransportButtons(null);
        _waveform.SetMediaDuration(0);

        if (stopDevice && client is not null)
        {
            // Once shutdown starts, its Handy teardown owns the final stop.
            try { await SessionController.DeviceCommandGate.WaitAsync(_lifetimeCts.Token); }
            catch (OperationCanceledException) when (ShutdownStarted) { return; }
            try
            {
                if (ReferenceEquals(SessionController.Handy, client))
                    await client.HsspStopAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
            {
                Log($"Could not stop Handy playback: {ex.Message}");
            }
            finally
            {
                SessionController.ReleaseDeviceCommandGate(client);
            }
        }

        if (ShutdownStarted) return;

        if (stopDevice && client is not null && ReferenceEquals(SessionController.Handy, client) && _script is not null)
        {
            try
            {
                await SessionController.EnsureCurrentScriptInstalledAsync(this, client);
            }
            catch (Exception ex) when (ex is HandyApiException or IOException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
            {
                if (!ShutdownStarted && ReferenceEquals(SessionController.Handy, client))
                {
                    Log($"Could not install the selected script after stopping: {ex.Message}");
                    await DisconnectHandyAsync();
                }
            }
        }

        if (ShutdownStarted) return;

        _hsspReady = stopDevice
                     && client is not null
                     && ReferenceEquals(SessionController.Handy, client)
                     && ReferenceEquals(SessionController.InstalledScriptClient, client)
                     && SessionController.InstalledScriptVersion == SessionController.ScriptVersion;
        var completionStatus = _mpvTransportFailureStatus ?? (_hsspReady ? "Handy ready" : "Idle");
        _mpvTransportFailureStatus = null;
        SetStatus(completionStatus);
    }
}
