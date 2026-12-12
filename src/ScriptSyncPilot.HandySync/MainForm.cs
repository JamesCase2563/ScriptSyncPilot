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
    private MinimalForm? _minimalForm;
    private readonly HandySyncSessionState _sessionState = new();
    private HandySyncSessionController? _sessionController;

    public MainForm() : this(AppSettings.Load(), key => new HandyApiClient(key)) { }

    internal bool IsMinimalMode => _minimalMode.IsMinimal;
    internal MinimalForm? MinimalView => _minimalForm;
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
        _attachMpvButton.Enabled = !_isClosing && !attached && SessionController.Mpv is null;
        _detachMpvButton.Enabled = !_isClosing && attached;
        _playVideoButton.Enabled = canPlay;
        _pauseVideoButton.Enabled = canPause;
    }
    void IHandySyncSessionHost.ApplyAcceptedOffset(int milliseconds)
    {
        _offsetSlider.SetValues(milliseconds, 0);
        _settings.DeviceOffsetMs = milliseconds;
        UpdateOffsetLabel();
        PublishSessionState();
    }
    void IHandySyncSessionHost.ApplyAcceptedStrokeRange(HandyApiClient.SliderStroke stroke)
    {
        _strokeSlider.SetValues(DeviceControlLogic.FromRelativeStroke(stroke.Min), DeviceControlLogic.FromRelativeStroke(stroke.Max));
        _settings.StrokeMinPercent = _strokeSlider.LowerValue;
        _settings.StrokeMaxPercent = _strokeSlider.UpperValue;
        UpdateStrokeLabel();
        PublishSessionState();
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
    bool IHandySyncSessionView.IsAdjustingOffset => _offsetSlider.IsBeingAdjusted;
    bool IHandySyncSessionView.IsAdjustingStroke => _strokeSlider.IsBeingAdjusted;

    void IHandyDevicePollHost.EnableDeviceControls(bool hasSlider)
    {
        _offsetSlider.Enabled = true;
        _strokeSlider.Enabled = hasSlider;
        PublishSessionState();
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
        PublishSessionState();
    }

    void IHandyDevicePollHost.AdoptStroke(HandyApiClient.SliderStroke value, bool changedExternally)
    {
        _strokeSlider.SetValues(DeviceControlLogic.FromRelativeStroke(value.Min), DeviceControlLogic.FromRelativeStroke(value.Max));
        _settings.StrokeMinPercent = _strokeSlider.LowerValue;
        _settings.StrokeMaxPercent = _strokeSlider.UpperValue;
        _strokeState.Text = changedExternally ? "changed by another app" : "applied";
        UpdateStrokeLabel();
        PublishSessionState();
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
        PublishSessionState();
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
        PublishSessionState();
    }
    void IHandyConnectionHost.ReportConnectionFailure(string status) => SetStatus(status);
    void IHandyConnectionHost.Log(string message) => Log(message);

    void IHandyDisconnectHost.SetDisconnectingState()
    {
        _hsspReady = false;
        _connectButton.Enabled = false;
        _disconnectButton.Enabled = false;
        PublishSessionState();
    }
    void IHandyDisconnectHost.SetDisconnectCompletedState(string status) => CompleteDisconnectUiState(teardownPending: false);
    void IHandyDisconnectHost.SetDisconnectPendingState() => CompleteDisconnectUiState(teardownPending: true);
    void IHandyDisconnectHost.ReportDisconnectFailure(Exception error) => LogStopFailure(error);
    bool IHandyShutdownHost.IsShutdownRequested => _isClosing;
    void IHandyShutdownHost.SetShutdownStartedState()
    {
        _isClosing = true;
        PublishSessionState();
    }
    void IHandyShutdownHost.SetShutdownPendingState() => Log("Shutdown is waiting for in-flight session work to finish.");
    void IHandyShutdownHost.ReportShutdownFailure(Exception error) => Log($"Shutdown cleanup failed: {error.Message}");
    void IHandyShutdownHost.SetShutdownCompletedState() { }

    void IHandyPlaybackHost.SetPlaybackAttached(bool attached) => _mpvAttached = attached;
    string IHandyPlaybackHost.MpvPipe => _mpvPipeBox.Text.Trim();
    bool IHandyPlaybackHost.HasScript => _script is not null;
    bool IHandyPlaybackHost.IsPlaybackClosing => _isClosing;
    void IHandyPlaybackHost.SetMpvAttachInProgress(bool inProgress) => UpdateView(() => _mpvAttachInProgress = inProgress);
    void IHandyPlaybackHost.SetMpvSessionAttached(bool attached, bool paused)
    {
        UpdateView(() =>
        {
            _mpvAttached = attached;
            SetStatus(paused ? "Video attached (paused)" : _hsspReady ? "Playing" : "Video playing (Handy not ready)");
        });
    }
    void IHandyPlaybackHost.SetMpvSessionDisconnected()
    {
        _mpvAttached = false;
        UpdateView(() => PublishSessionState());
    }
    void IHandyPlaybackHost.SetMpvDetaching(bool detaching) => UpdateView(() => _mpvDetaching = detaching);
    bool IHandyPlaybackHost.PlaybackReady => _hsspReady;
    void IHandyPlaybackHost.SetPlaybackReady(bool ready) => _hsspReady = ready;
    void IHandyPlaybackHost.SetPlaybackPosition(double seconds) => UpdateView(() => _waveform.SetPlayhead(seconds));
    void IHandyPlaybackHost.SetPlaybackDuration(double seconds) => UpdateView(() => _waveform.SetMediaDuration(seconds));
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
    Task IHandyPlaybackHost.OnMpvPauseChangedAsync(MpvSession session, bool paused) => SessionController.HandleMpvPauseChangedAsync(this, session, paused);
    void IHandyPlaybackHost.OnMpvPositionChanged(MpvSession session, double seconds) => _ = SessionController.HandleMpvPositionChangedAsync(this, session, seconds);
    void IHandyPlaybackHost.OnMpvDurationChanged(MpvSession session, double seconds) => OnMpvDurationChanged(session, seconds);
    void IHandyPlaybackHost.OnMpvSpeedChanged(MpvSession session) => _ = SessionController.HandleMpvSpeedChangedAsync(this, session);
    void IHandyPlaybackHost.OnMpvDisconnected(MpvSession session) => UpdateView(() =>
    {
        if (ReferenceEquals(SessionController.Mpv, session)) _ = SessionController.DetachMpvAsync();
    });
    Task IHandyPlaybackHost.DetachMpvAsync() => SessionController.DetachMpvAsync();
    void IHandyPlaybackHost.SetPlaybackControls(bool canAttach, bool canDetach, bool canPlay, bool canPause)
    {
        UpdateView(() =>
        {
            _attachMpvButton.Enabled = canAttach && !_isClosing;
            _detachMpvButton.Enabled = canDetach && !_isClosing;
            _playVideoButton.Enabled = canPlay;
            _pauseVideoButton.Enabled = canPause;
            PublishSessionState();
        });
    }
    void IHandyPlaybackHost.Log(string message) => Log(message);

    private void UpdateView(Action update)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => UpdateView(update)); }
            catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
            return;
        }
        update();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Shift | Keys.M))
        {
            EnterMinimalMode();
            return true;
        }
        if (HandyPlaybackShortcuts.TryHandle(this, SessionController, ref msg, keyData)) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override bool ProcessKeyPreview(ref Message m) =>
        HandyPlaybackShortcuts.TryHandle(this, SessionController, ref m, (Keys)(int)m.WParam | ModifierKeys)
        || base.ProcessKeyPreview(ref m);

    internal bool EnterMinimalMode()
    {
        if (_isClosing || IsDisposed) return false;
        var normalBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (!_minimalMode.Enter(new MinimalModeSnapshot(normalBounds, WindowState, TopMost, ContainsFocus)))
            return false;

        if (_minimalForm is null)
        {
            _minimalForm = new MinimalForm(this, SessionController) { StartPosition = FormStartPosition.Manual };
            _minimalForm.Location = _settings.MinimalWindowX is int x && _settings.MinimalWindowY is int y
                ? new Point(x, y) : Location;
            _minimalForm.LocationChanged += (_, _) =>
            {
                _settings.MinimalWindowX = _minimalForm.Left;
                _settings.MinimalWindowY = _minimalForm.Top;
            };
        }
        var area = Screen.FromRectangle(_minimalForm.Bounds).WorkingArea;
        _minimalForm.Location = new Point(
            Math.Clamp(_minimalForm.Left, area.Left, Math.Max(area.Left, area.Right - _minimalForm.Width)),
            Math.Clamp(_minimalForm.Top, area.Top, Math.Max(area.Top, area.Bottom - _minimalForm.Height)));
        PublishSessionState();
        Hide();
        _minimalForm.TopMost = true;
        _minimalForm.Show(this);
        _minimalForm.Activate();
        return true;
    }

    internal bool ExitMinimalMode()
    {
        if (!_minimalMode.Exit(out var snapshot)) return false;
        _minimalForm?.Hide();
        if (_minimalForm is not null) _minimalForm.TopMost = false;
        Show();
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _minimalForm?.Dispose();
            _sessionController?.DetachView(this);
            _sessionController?.Dispose();
        }
        base.Dispose(disposing);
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
        var minimalModeButton = new Button
        {
            Text = "Minimal mode", AutoSize = true,
            AccessibleDescription = "Open the compact always-on-top window (Ctrl+Shift+M)."
        };
        minimalModeButton.Click += (_, _) => EnterMinimalMode();
        _deviceToolTip.SetToolTip(minimalModeButton, "Minimal always-on-top mode (Ctrl+Shift+M)");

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
        buttons.Controls.Add(minimalModeButton);
        buttons.Controls.Add(_status);

        Controls.Add(_log);
        Controls.Add(_waveform);
        Controls.Add(buttons);
        Controls.Add(layout);
        Shown += (_, _) => FunscriptFileDrop.Attach(this, OpenDroppedScript, () => !_isClosing && !IsDisposed);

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
                    PublishSessionState();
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
        FormClosed += (_, _) =>
        {
            _minimalMode.Reset(out _);
            _sessionController.Dispose();
        };
        PublishSessionState();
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
            _mpvAttached && SessionController.Mpv is not null,
            SessionController.Handy is not null && _disconnectButton.Enabled && !SessionController.HandyDisconnecting,
            _mpvAttached && SessionController.Mpv is { IsPaused: false },
            _isClosing,
            status ?? _status.Text)
        {
            OffsetMilliseconds = _offsetSlider.LowerValue,
            StrokeMinimumPercent = _strokeSlider.LowerValue,
            StrokeMaximumPercent = _strokeSlider.UpperValue,
            CanEditOffset = _offsetSlider.Enabled && !_isClosing && !SessionController.HandyDisconnecting,
            CanEditStroke = _strokeSlider.Enabled && !_isClosing && !SessionController.HandyDisconnecting,
            CanToggleAttachment = (_attachMpvButton.Enabled || _detachMpvButton.Enabled) && !_isClosing,
            CanToggleConnection = (_connectButton.Enabled || _disconnectButton.Enabled) && !_isClosing,
            CanTogglePlayback = (_playVideoButton.Enabled || _pauseVideoButton.Enabled) && !_isClosing
        });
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
        SessionController.SyncTimer.Stop();
        _hsspReady = false;
        _mpvAttached = false;
        _videoTransportPending = false;
        var session = SessionController.Mpv;
        SessionController.Mpv = null;
        session?.Dispose();
    }

    internal void OpenDroppedScript(string path)
    {
        if (_isClosing || IsDisposed) return;
        LoadScript(path);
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
            if (SessionController.Mpv is { IsPaused: false } session) await OnMpvPauseChangedAsync(session, false);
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
        if (SessionController.Mpv is not null || _mpvAttachInProgress) return;
        if (_script is null)
        {
            Log("Cannot attach to mpv: load a funscript first.");
            SetStatus("Funscript required");
            return;
        }
        _mpvAttachInProgress = true;
        _mpvTransportFailureStatus = null;
        UpdateVideoTransportButtons(null);
        await SessionController.SessionTransitionGate.WaitAsync();
        try
        {
            SetStatus("Attaching to mpv video…");
            var session = new MpvSession();
            _lastKnownPos = session.PositionSeconds;
            _sincePosUpdate.Restart();
            SessionController.Mpv = session;
            session.PauseChanged += paused => _ = OnMpvPauseChangedAsync(session, paused);
            session.PositionChanged += pos => _ = OnMpvPositionChangedAsync(session, pos);
            session.DurationChanged += seconds => OnMpvDurationChanged(session, seconds);
            session.SpeedChanged += _ => OnMpvSpeedChanged(session);
            session.Disconnected += () => OnMpvDisconnected(session);
            await session.AttachAsync(_mpvPipeBox.Text.Trim(), _lifetimeCts.Token);
            if (ShutdownStarted) return;
            Log("Attached to mpv IPC pipe.");

            _mpvAttached = true;
            SessionController.SyncTimer.Start();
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
            SessionController.SessionTransitionGate.Release();
            _mpvAttachInProgress = false;
            UpdateVideoTransportButtons(SessionController.Mpv);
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
            SetStatus(SessionController.Mpv is null ? "Handy ready" : "Playing");

            if (SessionController.Mpv is { IsPaused: false } session)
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
        SetStatus(completionStatus ?? (SessionController.Mpv is null ? "Idle" : "Playing (no Handy)"));
    }

    private void OnMpvDurationChanged(MpvSession session, double seconds)
    {
        if (!ReferenceEquals(SessionController.Mpv, session) || IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            if (!ReferenceEquals(SessionController.Mpv, session)) return;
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
                if (ReferenceEquals(SessionController.Mpv, disconnectedSession)) _ = DetachMpvAsync();
            });
        }
        catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
    }

    private void OnWaveformSeekRequested(double seconds)
    {
        if (SessionController.Mpv is null) return;
        _ = SeekMpvAsync(seconds);
    }

    private async Task SeekMpvAsync(double seconds)
    {
        try
        {
            await SessionController.Mpv!.SeekAsync(seconds, _lifetimeCts.Token);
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
        if (!ReferenceEquals(SessionController.Mpv, session)) return;

        if (!IsDisposed && IsHandleCreated)
            BeginInvoke(() =>
            {
                if (ReferenceEquals(SessionController.Mpv, session)) _waveform.SetPlayhead(pos);
            });

        var expected = _lastKnownPos + (session.IsPaused ? 0 : _sincePosUpdate.Elapsed.TotalSeconds * (session.Speed ?? 1.0));
        var isSeek = Math.Abs(pos - expected) > 0.75;
        _lastKnownPos = pos;
        _sincePosUpdate.Restart();

        var client = SessionController.Handy;
        if (!_hsspReady || client is null || session.Speed != 1.0) return;

        if (isSeek && SessionController.Mpv is { IsPaused: false })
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
                if (_isClosing || !ReferenceEquals(SessionController.Mpv, session)) return;
                await OnMpvPauseChangedAsync(session, session.IsPaused);
            });
        }
        catch (InvalidOperationException) when (_isClosing || IsDisposed || !IsHandleCreated)
        {
        }
    }

    private async Task SetVideoPausedAsync(bool paused)
    {
        var session = SessionController.Mpv;
        if (!_mpvAttached || session is null || session.IsPaused == paused || _videoTransportPending) return;

        _videoTransportPending = true;
        UpdateVideoTransportButtons(session);
        try
        {
            await session.SetPauseAsync(paused, _lifetimeCts.Token);
            var wait = Stopwatch.StartNew();
            while (ReferenceEquals(SessionController.Mpv, session) && session.IsPaused != paused && wait.Elapsed < TimeSpan.FromSeconds(2))
                await Task.Delay(25, _lifetimeCts.Token);

            if (ReferenceEquals(SessionController.Mpv, session) && session.IsPaused != paused)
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

        var attached = _mpvAttached && session is not null && ReferenceEquals(SessionController.Mpv, session);
        _attachMpvButton.Enabled = !_isClosing && !_mpvAttachInProgress && !attached && SessionController.Mpv is null;
        _detachMpvButton.Enabled = !_isClosing && !_mpvDetaching && attached;
        _playVideoButton.Enabled = attached && !_videoTransportPending && session!.IsPaused;
        _pauseVideoButton.Enabled = attached && !_videoTransportPending && !session!.IsPaused;
        PublishSessionState();
    }

    private async Task OnMpvPauseChangedAsync(MpvSession session, bool paused)
    {
        if (!ReferenceEquals(SessionController.Mpv, session)) return;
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
        ReferenceEquals(SessionController.Mpv, session) && _hsspReady && ReferenceEquals(SessionController.Handy, client);

    // Late failures from a replaced mpv session or Handy client must not alter or report on the current target.
    private bool HandlePlaybackCommandFailure(MpvSession session, HandyApiClient client, string prefix, Exception ex)
        => HandlePlaybackCommandFailure(session, client, prefix, ex, Volatile.Read(ref _playbackCommandGeneration));

    private bool HandlePlaybackCommandFailure(MpvSession session, HandyApiClient client, string prefix, Exception ex, long commandGeneration)
    {
        if (!ReferenceEquals(SessionController.Mpv, session) || !ReferenceEquals(SessionController.Handy, client)
            || commandGeneration != Volatile.Read(ref _playbackCommandGeneration)) return false;
        if (ex is HandyApiRequestCanceledException { IsLifecycleCancellation: true }
            || (_lifetimeCts.IsCancellationRequested && ex is OperationCanceledException and not HandyApiTimeoutException))
            return false;

        Log($"{prefix}: {ex.Message}");
        _hsspReady = false;
        SessionController.SyncTimer.Stop();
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
        var session = SessionController.Mpv;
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
        UpdateVideoTransportButtons(SessionController.Mpv);
        await SessionController.SessionTransitionGate.WaitAsync();
        try
        {
            if (ShutdownStarted) ReleaseMpvAfterShutdown();
            else await DetachMpvCoreAsync(stopDevice);
        }
        finally
        {
            SessionController.SessionTransitionGate.Release();
            _mpvDetaching = false;
            UpdateVideoTransportButtons(SessionController.Mpv);
        }
    }

    private async Task DetachMpvCoreAsync(bool stopDevice = true)
    {
        SessionController.SyncTimer.Stop();
        var client = SessionController.Handy;
        _hsspReady = false;
        _mpvAttached = false;
        _videoTransportPending = false;
        SessionController.Mpv?.Dispose();
        SessionController.Mpv = null;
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
