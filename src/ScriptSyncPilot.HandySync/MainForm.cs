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
public sealed class MainForm : Form, IHandySyncSessionHost, IHandySyncSessionView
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

    private HandyApiClient? _handy { get => SessionController.Handy; set => SessionController.Handy = value; }
    private MpvSession? _mpv { get => SessionController.Mpv; set => SessionController.Mpv = value; }
    private System.Windows.Forms.Timer _syncTimer => SessionController.SyncTimer;
    private System.Windows.Forms.Timer _devicePollTimer => SessionController.DevicePollTimer;
    private SemaphoreSlim _deviceCommandGate => SessionController.DeviceCommandGate;
    private SemaphoreSlim _sessionTransitionGate => SessionController.SessionTransitionGate;
    private HandyApiClient? _installedScriptClient;
    private long _scriptVersion;
    private long _installedScriptVersion = -1;
    private Funscript? _script;
    private CancellationTokenSource? _offsetWriteCts { get => SessionController.OffsetWriteCts; set => SessionController.OffsetWriteCts = value; }
    private CancellationTokenSource? _strokeWriteCts { get => SessionController.StrokeWriteCts; set => SessionController.StrokeWriteCts = value; }
    private bool _deviceControlsSupported { get => SessionController.DeviceControlsSupported; set => SessionController.DeviceControlsSupported = value; }
    private bool _hasDeviceSlider { get => SessionController.HasDeviceSlider; set => SessionController.HasDeviceSlider = value; }
    private bool _devicePollBusy { get => SessionController.DevicePollBusy; set => SessionController.DevicePollBusy = value; }
    private int _devicePollTick { get => SessionController.DevicePollTick; set => SessionController.DevicePollTick = value; }
    private int _offsetEditVersion { get => SessionController.OffsetEditVersion; set => SessionController.OffsetEditVersion = value; }
    private int _strokeEditVersion { get => SessionController.StrokeEditVersion; set => SessionController.StrokeEditVersion = value; }
    private int _offsetInitialReadEditVersion { get => SessionController.OffsetInitialReadEditVersion; set => SessionController.OffsetInitialReadEditVersion = value; }
    private int _strokeInitialReadEditVersion { get => SessionController.StrokeInitialReadEditVersion; set => SessionController.StrokeInitialReadEditVersion = value; }
    private bool _offsetInitialReadFailed { get => SessionController.OffsetInitialReadFailed; set => SessionController.OffsetInitialReadFailed = value; }
    private bool _strokeInitialReadFailed { get => SessionController.StrokeInitialReadFailed; set => SessionController.StrokeInitialReadFailed = value; }
    private bool _offsetWriteFailed { get => SessionController.OffsetWriteFailed; set => SessionController.OffsetWriteFailed = value; }
    private bool _strokeWriteFailed { get => SessionController.StrokeWriteFailed; set => SessionController.StrokeWriteFailed = value; }
    private Dictionary<string, int> _pollFailureCounts => SessionController.PollFailureCounts;
    private bool _offsetWriteInFlight { get => SessionController.OffsetWriteInFlight; set => SessionController.OffsetWriteInFlight = value; }
    private bool _strokeWriteInFlight { get => SessionController.StrokeWriteInFlight; set => SessionController.StrokeWriteInFlight = value; }
    private int? _lastDeviceOffset { get => SessionController.LastDeviceOffset; set => SessionController.LastDeviceOffset = value; }
    private HandyApiClient.SliderStroke? _lastDeviceStroke { get => SessionController.LastDeviceStroke; set => SessionController.LastDeviceStroke = value; }
    private double? _strokeMinAbsolute { get => SessionController.StrokeMinAbsolute; set => SessionController.StrokeMinAbsolute = value; }
    private double? _strokeMaxAbsolute { get => SessionController.StrokeMaxAbsolute; set => SessionController.StrokeMaxAbsolute = value; }
    private double? _temperatureHighTrigger { get => SessionController.TemperatureHighTrigger; set => SessionController.TemperatureHighTrigger = value; }
    private double? _temperatureHysteresis { get => SessionController.TemperatureHysteresis; set => SessionController.TemperatureHysteresis = value; }
    private DeviceTemperatureBand _temperatureBand { get => SessionController.TemperatureBand; set => SessionController.TemperatureBand = value; }
    private long _clockOffsetMs { get => SessionController.ClockOffsetMs; set => SessionController.ClockOffsetMs = value; }
    private bool _hsspReady;
    private bool _mpvAttached;
    private bool _videoTransportPending;
    private string? _mpvTransportFailureStatus;
    private bool _mpvAttachInProgress;
    private bool _mpvDetaching;
    private Task? _handyDisconnectTask;
    private string? _disconnectCompletionStatus;
    private bool _isClosing { get => SessionController.IsClosing; set => SessionController.IsClosing = value; }
    private bool _handyDisconnecting { get => SessionController.HandyDisconnecting; set => SessionController.HandyDisconnecting = value; }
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
            async () => { await ConnectHandyAsync(); return _handy is not null; },
            DisconnectHandyAsync,
            SetVideoPausedAsync,
            value => ApplyOffsetFromView(value),
            (minimum, maximum) => ApplyStrokeRangeFromView(minimum, maximum));
        _sessionController.AttachView(this);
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

        _attachMpvButton.Click += async (_, _) => await SessionController.AttachMpvAsync();
        _detachMpvButton.Click += async (_, _) => await SessionController.DetachMpvAsync();
        _playVideoButton.Click += async (_, _) => await SessionController.SetVideoPausedAsync(false);
        _pauseVideoButton.Click += async (_, _) => await SessionController.SetVideoPausedAsync(true);
        _connectButton.Click += async (_, _) => await SessionController.ConnectHandyAsync();
        _disconnectButton.Click += async (_, _) => await SessionController.DisconnectHandyAsync();
        _waveform.SeekRequested += OnWaveformSeekRequested;
        _offsetSlider.ValuesChanged += (_, _) =>
        {
            _offsetEditVersion++;
            _offsetWriteFailed = false;
            UpdateOffsetLabel();
            _settings.DeviceOffsetMs = _offsetSlider.LowerValue;
            _offsetState.Text = _handy is null ? "not connected" : "pending";
            SessionController.SetOffset(_offsetSlider.LowerValue);
        };
        _strokeSlider.ValuesChanged += (_, _) =>
        {
            _strokeEditVersion++;
            _strokeWriteFailed = false;
            _strokeMinAbsolute = null;
            _strokeMaxAbsolute = null;
            UpdateStrokeLabel();
            _settings.StrokeMinPercent = _strokeSlider.LowerValue;
            _settings.StrokeMaxPercent = _strokeSlider.UpperValue;
            _strokeState.Text = _handy is null ? "not connected" : "pending";
            SessionController.SetStrokeRange(_strokeSlider.LowerValue, _strokeSlider.UpperValue);
        };
        _syncTimer.Tick += async (_, _) => await OnSyncTickAsync();
        _devicePollTimer.Tick += async (_, _) => await PollDeviceValuesAsync();
        Activated += async (_, _) => await PollDeviceValuesAsync();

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

            _lifetimeCts.Cancel();
            try
            {
                await DetachMpvForShutdownAsync();
            }
            catch (Exception)
            {
                Log("Could not fully detach mpv during shutdown; continuing cleanup.");
            }

            try
            {
                await DisconnectHandyAsync();
            }
            catch (Exception)
            {
                Log("Handy shutdown cleanup failed; closing the application.");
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
            _handy is not null && !_handyDisconnecting,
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
        _scriptVersion++;
        _scriptPathBox.Text = path;
        _waveform.SetScript(_script);
        Log($"Loaded funscript with {_script.Actions.Count} actions.");

        // The device keeps whatever hssp/setup last gave it, so a script swap has to be pushed or it plays the old one.
        if (_hsspReady) _ = ReSetupScriptAsync();
    }

    private async Task ReSetupScriptAsync()
    {
        var client = _handy;
        if (client is null || _script is null) return;

        _hsspReady = false;
        try
        {
            await EnsureCurrentScriptInstalledAsync(client, _lifetimeCts.Token);
            if (!ReferenceEquals(_handy, client) || _script is null) return;

            _hsspReady = true;
            if (_mpv is { IsPaused: false } session) await OnMpvPauseChangedAsync(session, false);
        }
        catch (Exception ex) when (ex is HandyApiException or IOException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            if (!ReferenceEquals(_handy, client)) return;
            Log($"Could not push new script to device: {ex.Message}");
            await DisconnectHandyAsync();
        }
    }

    private async Task EnsureCurrentScriptInstalledAsync(HandyApiClient client, CancellationToken cancellationToken)
    {
        var gateAcquired = false;
        try
        {
            await _deviceCommandGate.WaitAsync(cancellationToken);
            gateAcquired = true;
            while (ReferenceEquals(_handy, client))
            {
                var script = _script;
                if (script is null) return;

                var scriptVersion = _scriptVersion;
                if (ReferenceEquals(_installedScriptClient, client) && _installedScriptVersion == scriptVersion)
                    return;

                if (ShouldStopBeforeHsspSetup(_installedScriptClient, client))
                    await client.HsspStopAsync(cancellationToken);
                if (!ReferenceEquals(_handy, client)) return;
                if (!await SetupScriptOnDeviceAsync(client, script, scriptVersion, cancellationToken))
                {
                    if (!ReferenceEquals(_handy, client)) return;
                    continue;
                }

                _installedScriptClient = client;
                _installedScriptVersion = scriptVersion;

                if (scriptVersion == _scriptVersion && ReferenceEquals(script, _script))
                    return;
            }
        }
        finally
        {
            if (gateAcquired) ReleaseDeviceCommandGate(client);
        }
    }

    internal static bool ShouldStopBeforeHsspSetup(HandyApiClient? installedClient, HandyApiClient client) =>
        ReferenceEquals(installedClient, client);

    internal static bool ShouldStopOnDisconnect(HandyApiClient? installedClient, HandyApiClient client) =>
        ReferenceEquals(installedClient, client);

    private async Task<bool> SetupScriptOnDeviceAsync(HandyApiClient client, Funscript script, long scriptVersion, CancellationToken cancellationToken)
    {
        SetStatus("Uploading script…");
        var url = await client.UploadScriptCsvAsync(script.ToCsv(), cancellationToken);
        Log("Script upload complete; configuring HSSP.");

        if (!ReferenceEquals(_handy, client) || scriptVersion != _scriptVersion || !ReferenceEquals(script, _script))
            return false;

        await client.HsspSetupAsync(url, cancellationToken);
        Log("HSSP setup complete.");
        return true;
    }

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
        if (_handyDisconnecting) return;
        if (string.IsNullOrWhiteSpace(_connectionKeyBox.Text))
        {
            Log("Cannot connect to Handy: enter a connection key first.");
            SetStatus("Connection key required");
            return;
        }
        if (_script is null)
        {
            Log("Cannot connect to Handy: load a funscript first.");
            SetStatus("Funscript required");
            return;
        }

        _connectButton.Enabled = false;
        HandyApiClient? connectingClient = null;
        try
        {
            SetStatus("Connecting to Handy…");
            var client = _createHandyClient(_connectionKeyBox.Text.Trim());
            connectingClient = client;
            _deviceControlsSupported = false;
            _hasDeviceSlider = false;
            _offsetSlider.Enabled = false;
            _strokeSlider.Enabled = false;
            _offsetState.Text = "firmware unknown";
            _strokeState.Text = "firmware unknown";
            _handy = client;
            _lastDeviceOffset = null;
            _lastDeviceStroke = null;
            _offsetInitialReadFailed = false;
            _strokeInitialReadFailed = false;
            _offsetWriteFailed = false;
            _strokeWriteFailed = false;
            _devicePollTick = 0;

            await _deviceCommandGate.WaitAsync(_lifetimeCts.Token);
            bool isConnected;
            try
            {
                if (!ReferenceEquals(_handy, client)) return;
                isConnected = await client.IsConnectedAsync(_lifetimeCts.Token);
            }
            finally
            {
                ReleaseDeviceCommandGate(client);
            }

            if (!isConnected)
                throw new HandyApiException("Device reports not connected. Check the connection key.");
            Log("Handy device connected.");
            await CheckDeviceFirmwareAsync(client);
            if (!_deviceControlsSupported)
            {
                var firmwareState = _offsetState.Text;
                var status = firmwareState switch
                {
                    "unsupported firmware" => "Firmware v4+ required",
                    "firmware update required" => "Firmware update required",
                    _ => "Firmware unverified; connection stopped"
                };
                Log("Handy connection stopped before API v3 setup: device control requires verified firmware v4+ with a recognized status. Use the manufacturer's official firmware guidance if an update is required.");
                _disconnectCompletionStatus = status;
                await DisconnectHandyAsync();
                return;
            }

            await _deviceCommandGate.WaitAsync(_lifetimeCts.Token);
            try
            {
                if (!ReferenceEquals(_handy, client)) return;
                await client.SetModeAsync(mode: 1, _lifetimeCts.Token);
            }
            finally
            {
                ReleaseDeviceCommandGate(client);
            }
            Log("Device set to HSSP mode.");

            SetStatus("Measuring clock offset…");
            await _deviceCommandGate.WaitAsync(_lifetimeCts.Token);
            try
            {
                if (!ReferenceEquals(_handy, client)) return;
                _clockOffsetMs = await client.EstimateClockOffsetMsAsync(samples: 15, _lifetimeCts.Token);
            }
            finally
            {
                ReleaseDeviceCommandGate(client);
            }
            Log($"Estimated client-server clock offset: {_clockOffsetMs} ms.");

            await ReadAndAdoptDeviceControlsAsync(client);
            if (!ReferenceEquals(_handy, client) || _isClosing) return;

            await EnsureCurrentScriptInstalledAsync(client, _lifetimeCts.Token);
            if (!ReferenceEquals(_handy, client) || _script is null) return;

            _hsspReady = true;
            _disconnectButton.Enabled = true;
            SetStatus(_mpv is null ? "Handy ready" : "Playing");

            if (_mpv is { IsPaused: false } session)
                await OnMpvPauseChangedAsync(session, false);
        }
        catch (Exception ex) when (ex is HandyApiException or IOException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            if (_handyDisconnecting || connectingClient is not null && !ReferenceEquals(_handy, connectingClient)) return;
            Log($"Handy error: {ex.Message}");
            var connectFailureStatus = ex is HandyApiTimeoutException && ex.Message.StartsWith("info:", StringComparison.Ordinal)
                ? "Firmware unverified; Handy disconnected"
                : "Handy error; see log";
            _disconnectCompletionStatus = connectFailureStatus;
            await DisconnectHandyAsync();
            SetStatus(connectFailureStatus);
        }
        finally
        {
            _connectButton.Enabled = !_hsspReady && !_handyDisconnecting && !_isClosing;
        }
    }

    private async Task CheckDeviceFirmwareAsync(HandyApiClient client)
    {
        try
        {
            await _deviceCommandGate.WaitAsync(_lifetimeCts.Token);
            HandyApiClient.DeviceInfo info;
            try
            {
                if (!ReferenceEquals(_handy, client)) return;
                info = await client.GetInfoAsync(_lifetimeCts.Token);
            }
            finally
            {
                ReleaseDeviceCommandGate(client);
            }

            var modelName = FormatDeviceDiagnosticValue(info.ModelName);
            Log($"Device hardware: model name {modelName}, model number {info.ModelNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not reported"}, model variant {info.ModelVariant?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not reported"}.");

            var firmwareVersion = FormatDeviceDiagnosticValue(info.FirmwareVersion);
            var firmwareGate = GetFirmwareGateState(info.FirmwareVersion, info.FirmwareStatus);
            _deviceControlsSupported = firmwareGate == FirmwareGateState.Supported;
            if (!_deviceControlsSupported)
            {
                var stateText = firmwareGate switch
                {
                    FirmwareGateState.UnsupportedVersion => "unsupported firmware",
                    FirmwareGateState.UpdateRequired => "firmware update required",
                    _ => "firmware unknown"
                };
                _offsetState.Text = stateText;
                _strokeState.Text = stateText;
                Log($"Device controls unavailable: firmware {firmwareVersion}, status {info.FirmwareStatus} ({stateText}).");
            }
            else
            {
                Log($"Device firmware supported: {firmwareVersion}, status {info.FirmwareStatus}.");
            }
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
        {
            _deviceControlsSupported = false;
            _offsetSlider.Enabled = false;
            _strokeSlider.Enabled = false;
            _offsetState.Text = "firmware unknown";
            _strokeState.Text = "firmware unknown";
            Log($"Could not verify device firmware; device controls are disabled: {ex.Message}");
            if (IsRequestTimeout(ex)) throw;
        }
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

    private static bool IsRequestTimeout(Exception ex) =>
        ex is HandyApiTimeoutException;

    private async Task ReadAndAdoptDeviceControlsAsync(HandyApiClient client)
    {
        if (!_deviceControlsSupported) return;
        var gateAcquired = false;
        try
        {
            await _deviceCommandGate.WaitAsync(_lifetimeCts.Token);
            gateAcquired = true;
            if (!ReferenceEquals(_handy, client) || _handyDisconnecting) return;

            try
            {
                var capabilities = await client.GetCapabilitiesAsync(_lifetimeCts.Token);
                if (capabilities.SliderCount is < 0 or null)
                {
                    _hasDeviceSlider = false;
                    _strokeState.Text = "capabilities unavailable";
                    Log("Device slider capability is missing or invalid; stroke controls are disabled.");
                }
                else
                {
                    _hasDeviceSlider = capabilities.SliderCount > 0;
                    if (!_hasDeviceSlider)
                    {
                        _strokeState.Text = "no slider";
                        Log("Device has no slider; stroke controls are disabled.");
                    }
                }
            }
            catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
            {
                if (IsRequestTimeout(ex)) throw;
                _hasDeviceSlider = false;
                _strokeState.Text = "capabilities unavailable";
                Log($"Could not read device capabilities: {ex.Message}");
            }

            try
            {
                var settings = await client.GetSliderSettingsAsync(_lifetimeCts.Token);
                _temperatureHighTrigger = settings.TemperatureHighTrigger;
                _temperatureHysteresis = settings.TemperatureHysteresis;
                _deviceToolTip.SetToolTip(_strokeSlider,
                    $"Physical slider {settings.PhysicalMinMm:F0}-{settings.PhysicalMaxMm:F0} mm, "
                    + $"speed {settings.MinSpeedMmPerSecond:F0}-{settings.MaxSpeedMmPerSecond:F0} mm/s.");
            }
            catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
            {
                if (IsRequestTimeout(ex)) throw;
                _temperatureHighTrigger = null;
                _temperatureHysteresis = null;
                _deviceToolTip.SetToolTip(_strokeSlider, string.Empty);
                Log($"Could not read physical slider settings: {ex.Message}");
            }

            try
            {
                var currentOffset = await client.GetOffsetAsync(_lifetimeCts.Token);
                _offsetInitialReadFailed = false;
                _offsetWriteFailed = false;
                _lastDeviceOffset = currentOffset;
                Log($"Device HSTP offset on connect: {currentOffset} ms.");
                _offsetSlider.SetValues(currentOffset, 0);
                _settings.DeviceOffsetMs = currentOffset;
                UpdateOffsetLabel();
                _offsetState.Text = "applied";
            }
            catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
            {
                if (IsRequestTimeout(ex)) throw;
                _offsetInitialReadFailed = true;
                _offsetInitialReadEditVersion = _offsetEditVersion;
                _offsetWriteFailed = false;
                _offsetState.Text = "not applied";
                Log($"Could not read device offset: {ex.Message}");
            }

            if (_hasDeviceSlider)
            {
                try
                {
                    var currentStroke = await client.GetStrokeAsync(_lifetimeCts.Token);
                    _strokeInitialReadFailed = false;
                    _strokeWriteFailed = false;
                    _lastDeviceStroke = currentStroke;
                    Log($"Device stroke on connect: {currentStroke.Min:P0}-{currentStroke.Max:P0} "
                        + $"({currentStroke.MinAbsolute:F1}-{currentStroke.MaxAbsolute:F1} mm).");
                    _strokeSlider.SetValues((int)Math.Round(currentStroke.Min * 100), (int)Math.Round(currentStroke.Max * 100));
                    _strokeMinAbsolute = currentStroke.MinAbsolute;
                    _strokeMaxAbsolute = currentStroke.MaxAbsolute;
                    _settings.StrokeMinPercent = _strokeSlider.LowerValue;
                    _settings.StrokeMaxPercent = _strokeSlider.UpperValue;
                    UpdateStrokeLabel();
                    _strokeState.Text = "applied";
                }
                catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
                {
                    if (IsRequestTimeout(ex)) throw;
                    _strokeInitialReadFailed = true;
                    _strokeInitialReadEditVersion = _strokeEditVersion;
                    _strokeWriteFailed = false;
                    _strokeState.Text = "not applied";
                    Log($"Could not read device stroke: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested)
        {
        }
        finally
        {
            if (gateAcquired) ReleaseDeviceCommandGate(client);
        }

        if (_deviceControlsSupported && ReferenceEquals(_handy, client) && !_handyDisconnecting
            && !_isClosing && !_lifetimeCts.IsCancellationRequested)
        {
            _offsetSlider.Enabled = true;
            _strokeSlider.Enabled = _hasDeviceSlider;
            _devicePollTimer.Start();
        }
    }

    private Task DisconnectHandyAsync()
    {
        if (_handyDisconnectTask is { IsCompleted: false }) return _handyDisconnectTask;
        if (_handyDisconnecting) return Task.CompletedTask;
        return _handyDisconnectTask = DisconnectHandyCoreAsync();
    }

    private async Task DisconnectHandyCoreAsync()
    {
        _handyDisconnecting = true;
        _devicePollTimer.Stop();
        _pollFailureCounts.Clear();
        CancelPendingDeviceWrites();

        var client = _handy;
        var shouldStopDevice = client is not null && ShouldStopOnDisconnect(_installedScriptClient, client);
        _handy = null;
        _hsspReady = false;
        _installedScriptClient = null;
        _installedScriptVersion = -1;
        _disconnectButton.Enabled = false;
        _connectButton.Enabled = false;

        client?.CancelPendingRequests();
        var gateWait = _deviceCommandGate.WaitAsync();
        try
        {
            await gateWait.WaitAsync(_disconnectDrainTimeout);
        }
        catch (TimeoutException)
        {
            Log("Disconnect drain exceeded its time budget; retaining the client until in-flight work releases the command gate.");
            CompleteDisconnectUiState(teardownPending: true);
            _ = FinishDeferredDisconnectAsync(gateWait, client, shouldStopDevice);
            return;
        }

        var teardownCompleted = await StopAndDisposeAfterDrainAsync(gateWait, client, shouldStopDevice);
        CompleteDisconnectUiState(teardownPending: !teardownCompleted);
    }

    private async Task FinishDeferredDisconnectAsync(Task gateWait, HandyApiClient? client, bool shouldStopDevice)
    {
        var teardownCompleted = await StopAndDisposeAfterDrainAsync(gateWait, client, shouldStopDevice).ConfigureAwait(false);
        if (teardownCompleted) CompleteDeferredDisconnectUiState();
    }

    private async Task<bool> StopAndDisposeAfterDrainAsync(Task gateWait, HandyApiClient? client, bool shouldStopDevice)
    {
        await gateWait.ConfigureAwait(false);
        Task? stopTask = null;
        var teardownDeferred = false;
        try
        {
            if (client is not null && shouldStopDevice)
            {
                stopTask = client.HsspStopForDisconnectAsync();
                try
                {
                    await stopTask.WaitAsync(DisconnectStopWaitTimeout);
                }
                catch (TimeoutException)
                {
                    Log("Handy stop exceeded its disconnect time budget; retaining the client until the request completes.");
                    teardownDeferred = true;
                    _ = FinishDeferredStopAndDisposeAsync(stopTask, client);
                }
                catch (Exception ex)
                {
                    LogStopFailure(ex);
                }
            }
        }
        finally
        {
            if (!teardownDeferred && client is not null && !client.PendingRequestsCompleted.IsCompleted)
            {
                Log("Handy request is still pending after cancellation; retaining the client and command gate until transport completion.");
                teardownDeferred = true;
                _ = FinishDeferredStopAndDisposeAsync(Task.CompletedTask, client);
            }
            if (!teardownDeferred) DisposeDisconnectedClientAndReleaseGate(client);
        }
        return !teardownDeferred;
    }

    private async Task FinishDeferredStopAndDisposeAsync(Task stopTask, HandyApiClient client)
    {
        try
        {
            await stopTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogStopFailure(ex);
        }
        finally
        {
            await client.PendingRequestsCompleted.ConfigureAwait(false);
            DisposeDisconnectedClientAndReleaseGate(client);
            CompleteDeferredDisconnectUiState();
        }
    }

    private void CompleteDeferredDisconnectUiState()
    {
        if (IsDisposed || _isClosing || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                if (!IsDisposed && !_isClosing)
                    CompleteDisconnectUiState(teardownPending: false);
            });
        }
        catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
    }

    private void LogStopFailure(Exception ex)
    {
        if (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
            Log($"Could not stop Handy playback: {ex.Message}");
        else
            Log("Could not stop Handy playback: request failed; device state is unknown.");
    }

    private void DisposeDisconnectedClientAndReleaseGate(HandyApiClient? client)
    {
        try
        {
            client?.Dispose();
        }
        catch (Exception) { Log("Could not dispose the disconnected Handy client."); }
        finally { _deviceCommandGate.Release(); }
    }

    private void ReleaseDeviceCommandGate(HandyApiClient client)
    {
        var drain = client.PendingRequestsCompleted;
        if (drain.IsCompleted)
            _deviceCommandGate.Release();
        else
            _ = drain.ContinueWith(_ => _deviceCommandGate.Release(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void CompleteDisconnectUiState(bool teardownPending)
    {
        if (!teardownPending) _handyDisconnecting = false;
        _offsetState.Text = "not connected";
        _strokeState.Text = "not connected";
        _offsetSlider.Enabled = true;
        _strokeSlider.Enabled = true;
        _strokeMinAbsolute = null;
        _strokeMaxAbsolute = null;
        UpdateStrokeLabel();
        _deviceToolTip.SetToolTip(_strokeSlider, string.Empty);
        _temperatureHighTrigger = null;
        _temperatureHysteresis = null;
        _temperatureValue.Text = "Motor -- °C";
        _temperatureValue.ForeColor = SystemColors.ControlText;
        _temperatureValue.BackColor = SystemColors.Control;
        _temperatureBand = DeviceTemperatureBand.Normal;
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
        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + _clockOffsetMs;
    private long DeviceTimeMs(double mpvPositionSeconds) => (long)(mpvPositionSeconds * 1000);

    private void UpdateOffsetLabel() => _offsetValue.Text = $"{_offsetSlider.LowerValue:+#;-#;0} ms";

    private void UpdateStrokeLabel() => _strokeValue.Text = _strokeMinAbsolute is double minMm && _strokeMaxAbsolute is double maxMm
        ? $"{_strokeSlider.LowerValue}-{_strokeSlider.UpperValue} % ({minMm:F1}-{maxMm:F1} mm)"
        : $"{_strokeSlider.LowerValue}-{_strokeSlider.UpperValue} %";

    private void CancelPendingDeviceWrites()
    {
        _offsetWriteCts?.Cancel();
        _strokeWriteCts?.Cancel();
        _offsetWriteCts = null;
        _strokeWriteCts = null;
    }

    private void ScheduleOffsetWrite()
    {
        var client = _handy;
        if (client is null || !_deviceControlsSupported || _handyDisconnecting) return;
        _offsetWriteCts?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        _offsetWriteCts = cancellation;
        _ = WriteOffsetAfterDebounceAsync(client, _offsetSlider.LowerValue, cancellation);
    }

    private void ApplyOffsetFromView(int milliseconds) => SessionController.ScheduleOffsetWrite(milliseconds);

    private async Task WriteOffsetAfterDebounceAsync(HandyApiClient client, int offset, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            await Task.Delay(200, token);
            await _deviceCommandGate.WaitAsync(token);
            try
            {
                if (token.IsCancellationRequested || !_deviceControlsSupported || _handyDisconnecting || !ReferenceEquals(_handy, client)
                    || !ReferenceEquals(_offsetWriteCts, cancellation)) return;
                _offsetWriteInFlight = true;
                await client.SetOffsetAsync(offset, token);
                if (token.IsCancellationRequested || !ReferenceEquals(_offsetWriteCts, cancellation)) return;
                _offsetWriteFailed = false;
                _offsetInitialReadFailed = false;
                _lastDeviceOffset = offset;
                _offsetState.Text = "applied";
                Log($"Device offset applied: {offset} ms.");
            }
            finally
            {
                _offsetWriteInFlight = false;
                ReleaseDeviceCommandGate(client);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException ex)
        {
            if (ReferenceEquals(_offsetWriteCts, cancellation))
            {
                _offsetWriteFailed = true;
                _offsetState.Text = "not confirmed";
                Log($"Device offset write timed out: {ex.Message}");
            }
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or ObjectDisposedException)
        {
            if (!token.IsCancellationRequested && ReferenceEquals(_offsetWriteCts, cancellation))
            {
                _offsetWriteFailed = true;
                _offsetState.Text = "not confirmed";
                Log($"Device offset write failed: {ex.Message}");
            }
        }
        finally
        {
            if (ReferenceEquals(_offsetWriteCts, cancellation)) _offsetWriteCts = null;
            cancellation.Dispose();
        }
    }

    private void ScheduleStrokeWrite()
    {
        var client = _handy;
        if (client is null || !_deviceControlsSupported || !_hasDeviceSlider || _handyDisconnecting) return;
        _strokeWriteCts?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        _strokeWriteCts = cancellation;
        _ = WriteStrokeAfterDebounceAsync(client, _strokeSlider.LowerValue, _strokeSlider.UpperValue, cancellation);
    }

    private void ApplyStrokeRangeFromView(int minimumPercent, int maximumPercent) => SessionController.ScheduleStrokeWrite(minimumPercent, maximumPercent);

    private async Task WriteStrokeAfterDebounceAsync(HandyApiClient client, int minimum, int maximum, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            await Task.Delay(200, token);
            await _deviceCommandGate.WaitAsync(token);
            try
            {
                if (token.IsCancellationRequested || !_deviceControlsSupported || !_hasDeviceSlider || _handyDisconnecting || !ReferenceEquals(_handy, client)
                    || !ReferenceEquals(_strokeWriteCts, cancellation)) return;
                _strokeWriteInFlight = true;
                var accepted = await client.SetStrokeAsync(
                    DeviceControlLogic.ToRelativeStroke(minimum), DeviceControlLogic.ToRelativeStroke(maximum), token);
                if (token.IsCancellationRequested || !ReferenceEquals(_strokeWriteCts, cancellation)) return;
                _strokeWriteFailed = false;
                _strokeInitialReadFailed = false;
                _lastDeviceStroke = accepted;
                _strokeMinAbsolute = accepted.MinAbsolute;
                _strokeMaxAbsolute = accepted.MaxAbsolute;
                _strokeSlider.SetValues(
                    DeviceControlLogic.FromRelativeStroke(accepted.Min), DeviceControlLogic.FromRelativeStroke(accepted.Max));
                _settings.StrokeMinPercent = _strokeSlider.LowerValue;
                _settings.StrokeMaxPercent = _strokeSlider.UpperValue;
                UpdateStrokeLabel();
                _strokeState.Text = "applied";
                Log($"Device stroke applied: {accepted.Min:P0}-{accepted.Max:P0} ({accepted.MinAbsolute:F1}-{accepted.MaxAbsolute:F1} mm).");
            }
            finally
            {
                _strokeWriteInFlight = false;
                ReleaseDeviceCommandGate(client);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException ex)
        {
            if (ReferenceEquals(_strokeWriteCts, cancellation))
            {
                _strokeWriteFailed = true;
                _strokeState.Text = "not confirmed";
                Log($"Device stroke write timed out: {ex.Message}");
            }
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or ObjectDisposedException)
        {
            if (!token.IsCancellationRequested && ReferenceEquals(_strokeWriteCts, cancellation))
            {
                _strokeWriteFailed = true;
                _strokeState.Text = "not confirmed";
                Log($"Device stroke write failed: {ex.Message}");
            }
        }
        finally
        {
            if (ReferenceEquals(_strokeWriteCts, cancellation)) _strokeWriteCts = null;
            cancellation.Dispose();
        }
    }

    private async Task PollDeviceValuesAsync()
    {
        var client = _handy;
        if (_devicePollBusy || client is null || !_deviceControlsSupported || !IsCurrentPollClient(client)) return;
        _devicePollBusy = true;
        if (!await _deviceCommandGate.WaitAsync(0))
        {
            _devicePollBusy = false;
            return;
        }

        var offsetVersion = _offsetEditVersion;
        var strokeVersion = _strokeEditVersion;
        var endpoint = "hstp/offset";
        try
        {
            var offset = await client.GetOffsetAsync(_lifetimeCts.Token);
            if (!IsCurrentPollClient(client)) return;
            _pollFailureCounts.Remove(endpoint);
            var mayApplyOffset = DeviceControlLogic.ShouldApplyPolledValue(
                offsetVersion, _offsetEditVersion, _offsetWriteCts is not null || _offsetWriteFailed,
                _offsetWriteInFlight, _offsetSlider.IsBeingAdjusted);
            var canAdoptOffset = mayApplyOffset
                                 && (!_offsetInitialReadFailed || offsetVersion == _offsetInitialReadEditVersion);
            if (_lastDeviceOffset is int previousOffset && previousOffset != offset && canAdoptOffset)
            {
                _offsetSlider.SetValues(offset, 0);
                UpdateOffsetLabel();
                _settings.DeviceOffsetMs = offset;
                _offsetState.Text = "changed by another app";
                Log($"Device offset changed externally: {previousOffset} -> {offset} ms.");
            }
            else if (_lastDeviceOffset is null && canAdoptOffset)
            {
                _offsetSlider.SetValues(offset, 0);
                UpdateOffsetLabel();
                _settings.DeviceOffsetMs = offset;
                _offsetState.Text = "applied";
                _offsetInitialReadFailed = false;
            }
            else if (_lastDeviceOffset == offset && mayApplyOffset && !_offsetWriteFailed
                     && _offsetState.Text == "device values unknown")
            {
                _offsetState.Text = "applied";
            }
            if (canAdoptOffset) _lastDeviceOffset = offset;

            if (_hasDeviceSlider)
            {
                if (!IsCurrentPollClient(client)) return;
                endpoint = "slider/stroke";
                var stroke = await client.GetStrokeAsync(_lifetimeCts.Token);
                if (!IsCurrentPollClient(client)) return;
                _pollFailureCounts.Remove(endpoint);
                var mayApplyStroke = DeviceControlLogic.ShouldApplyPolledValue(
                    strokeVersion, _strokeEditVersion, _strokeWriteCts is not null || _strokeWriteFailed,
                    _strokeWriteInFlight, _strokeSlider.IsBeingAdjusted);
                var canAdoptStroke = mayApplyStroke
                                     && (!_strokeInitialReadFailed || strokeVersion == _strokeInitialReadEditVersion);
                if (_lastDeviceStroke is { } previousStroke
                    && (previousStroke.Min != stroke.Min || previousStroke.Max != stroke.Max) && canAdoptStroke)
                {
                    _strokeSlider.SetValues(
                        DeviceControlLogic.FromRelativeStroke(stroke.Min), DeviceControlLogic.FromRelativeStroke(stroke.Max));
                    _settings.StrokeMinPercent = _strokeSlider.LowerValue;
                    _settings.StrokeMaxPercent = _strokeSlider.UpperValue;
                    _strokeState.Text = "changed by another app";
                    Log($"Device stroke changed externally: {previousStroke.Min:P0}-{previousStroke.Max:P0} -> {stroke.Min:P0}-{stroke.Max:P0}.");
                }
                else if (_lastDeviceStroke is null && canAdoptStroke)
                {
                    _strokeSlider.SetValues(
                        DeviceControlLogic.FromRelativeStroke(stroke.Min), DeviceControlLogic.FromRelativeStroke(stroke.Max));
                    _settings.StrokeMinPercent = _strokeSlider.LowerValue;
                    _settings.StrokeMaxPercent = _strokeSlider.UpperValue;
                    _strokeState.Text = "applied";
                    _strokeInitialReadFailed = false;
                }
                else if (_lastDeviceStroke is { } knownStroke
                         && knownStroke.Min == stroke.Min && knownStroke.Max == stroke.Max
                         && mayApplyStroke && !_strokeWriteFailed && _strokeState.Text == "device values unknown")
                {
                    _strokeState.Text = "applied";
                }
                if (canAdoptStroke)
                {
                    _lastDeviceStroke = stroke;
                    _strokeMinAbsolute = stroke.MinAbsolute;
                    _strokeMaxAbsolute = stroke.MaxAbsolute;
                    UpdateStrokeLabel();
                }
            }

            _devicePollTick++;
            if (_hasDeviceSlider && _devicePollTick % 3 == 0)
            {
                if (!IsCurrentPollClient(client)) return;
                endpoint = "slider/state";
                await UpdateTemperatureAsync(client);
                if (!IsCurrentPollClient(client)) return;
                _pollFailureCounts.Remove(endpoint);
            }
        }
        catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or ObjectDisposedException or OperationCanceledException)
        {
            if (!IsCurrentPollClient(client)) return;
            var failureCount = _pollFailureCounts.GetValueOrDefault(endpoint) + 1;
            _pollFailureCounts[endpoint] = failureCount;
            if (failureCount == 1)
            {
                Log($"Device value polling failed: {endpoint}: {ex.Message}");
            }
            if (endpoint == "slider/state")
            {
                _temperatureValue.Text = "Motor -- °C (unavailable)";
                _temperatureValue.ForeColor = SystemColors.ControlText;
                _temperatureValue.BackColor = SystemColors.Control;
                _temperatureBand = DeviceTemperatureBand.Normal;
            }
            if (failureCount >= 3)
            {
                if (endpoint == "hstp/offset" && !_offsetWriteFailed) _offsetState.Text = "device values unknown";
                if (endpoint == "slider/stroke" && !_strokeWriteFailed) _strokeState.Text = "device values unknown";
            }
        }
        finally
        {
            ReleaseDeviceCommandGate(client);
            _devicePollBusy = false;
        }
    }

    private bool IsCurrentPollClient(HandyApiClient client) =>
        ReferenceEquals(_handy, client) && !_handyDisconnecting && !_isClosing && !_lifetimeCts.IsCancellationRequested;

    private async Task UpdateTemperatureAsync(HandyApiClient client)
    {
        if (!IsCurrentPollClient(client)) return;
        var state = await client.GetSliderStateAsync(_lifetimeCts.Token);
        if (!IsCurrentPollClient(client)) return;
        var temperature = state.MotorTemperature;
        var trigger = _temperatureHighTrigger ?? 75;
        var hysteresis = _temperatureHysteresis ?? 10;
        var previousBand = _temperatureBand;
        _temperatureBand = DeviceControlLogic.GetTemperatureBand(previousBand, temperature, trigger, hysteresis);

        _temperatureValue.Text = _temperatureBand switch
        {
            DeviceTemperatureBand.Hot => $"Motor {temperature:F1} °C (High)",
            DeviceTemperatureBand.Warm => $"Motor {temperature:F1} °C (Warm)",
            _ => $"Motor {temperature:F1} °C"
        };
        _temperatureValue.ForeColor = _temperatureBand == DeviceTemperatureBand.Warm ? Color.DarkGoldenrod : SystemColors.ControlText;
        _temperatureValue.BackColor = _temperatureBand == DeviceTemperatureBand.Hot ? Color.MistyRose : SystemColors.Control;
        if (previousBand != _temperatureBand)
            Log($"Motor temperature state: {previousBand} -> {_temperatureBand} ({temperature:F1} °C, trigger {trigger:F1} °C).");
        await Task.CompletedTask;
    }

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

        var client = _handy;
        if (!_hsspReady || client is null || session.Speed != 1.0) return;

        if (isSeek && _mpv is { IsPaused: false })
        {
            var commandGeneration = Interlocked.Increment(ref _playbackCommandGeneration);
            try
            {
                await _deviceCommandGate.WaitAsync(_lifetimeCts.Token);
                try
                {
                    if (!IsCurrentPlaybackContext(session, client)
                        || session.IsPaused || session.Speed != 1.0) return;
                    await client.HsspPlayAsync(DeviceTimeMs(pos), EstimatedServerTimeMs(), ct: _lifetimeCts.Token);
                }
                finally
                {
                    ReleaseDeviceCommandGate(client);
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
        var client = _handy;
        if (!_hsspReady || client is null)
        {
            SetStatus(session.IsPaused ? "Video paused (Handy not ready)" : "Video playing (Handy not ready)");
            return;
        }

        var commandGeneration = Interlocked.Increment(ref _playbackCommandGeneration);
        try
        {
            await _deviceCommandGate.WaitAsync(_lifetimeCts.Token);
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
                ReleaseDeviceCommandGate(client);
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
        ReferenceEquals(_mpv, session) && _hsspReady && ReferenceEquals(_handy, client);

    // Late failures from a replaced mpv session or Handy client must not alter or report on the current target.
    private bool HandlePlaybackCommandFailure(MpvSession session, HandyApiClient client, string prefix, Exception ex)
        => HandlePlaybackCommandFailure(session, client, prefix, ex, Volatile.Read(ref _playbackCommandGeneration));

    private bool HandlePlaybackCommandFailure(MpvSession session, HandyApiClient client, string prefix, Exception ex, long commandGeneration)
    {
        if (!ReferenceEquals(_mpv, session) || !ReferenceEquals(_handy, client)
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
        var client = _handy;
        var session = _mpv;
        if (!_hsspReady || client is null || session is not { IsPaused: false, Speed: 1.0 }) return;
        var commandGeneration = Interlocked.Increment(ref _playbackCommandGeneration);
        try
        {
            await _deviceCommandGate.WaitAsync(_lifetimeCts.Token);
            try
            {
                if (!IsCurrentPlaybackContext(session, client)
                    || session.IsPaused || session.Speed != 1.0) return;
                await client.HsspSyncTimeAsync(DeviceTimeMs(session.PositionSeconds), EstimatedServerTimeMs(), ct: _lifetimeCts.Token);
            }
            finally
            {
                ReleaseDeviceCommandGate(client);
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
        var client = _handy;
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
            try { await _deviceCommandGate.WaitAsync(_lifetimeCts.Token); }
            catch (OperationCanceledException) when (ShutdownStarted) { return; }
            try
            {
                if (ReferenceEquals(_handy, client))
                    await client.HsspStopAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or TaskCanceledException or ObjectDisposedException)
            {
                Log($"Could not stop Handy playback: {ex.Message}");
            }
            finally
            {
                ReleaseDeviceCommandGate(client);
            }
        }

        if (ShutdownStarted) return;

        if (stopDevice && client is not null && ReferenceEquals(_handy, client) && _script is not null)
        {
            try
            {
                await EnsureCurrentScriptInstalledAsync(client, _lifetimeCts.Token);
            }
            catch (Exception ex) when (ex is HandyApiException or IOException or HttpRequestException or TaskCanceledException or ObjectDisposedException)
            {
                if (!ShutdownStarted && ReferenceEquals(_handy, client))
                {
                    Log($"Could not install the selected script after stopping: {ex.Message}");
                    await DisconnectHandyAsync();
                }
            }
        }

        if (ShutdownStarted) return;

        _hsspReady = stopDevice
                     && client is not null
                     && ReferenceEquals(_handy, client)
                     && ReferenceEquals(_installedScriptClient, client)
                     && _installedScriptVersion == _scriptVersion;
        var completionStatus = _mpvTransportFailureStatus ?? (_hsspReady ? "Handy ready" : "Idle");
        _mpvTransportFailureStatus = null;
        SetStatus(completionStatus);
    }
}
