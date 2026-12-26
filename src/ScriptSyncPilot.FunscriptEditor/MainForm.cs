using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.FunscriptEditor;

/// <summary>
/// Standalone funscript editor: draw/drag points on a zoomable timeline track.
/// Optionally syncs playback with an mpv instance — either one this editor
/// launches for the loaded video, or an already-running one such as
/// VR-Flat-Player's, attached over its IPC pipe (see MpvSession).
/// </summary>
public sealed class MainForm : Form, IEditorSessionView
{
    private enum KeypadPlaybackDirection { Forward, Backward }
    private enum KeypadSpeedMode { WholeNumber, Fractional }


    private readonly EditorSettings _settings;
    private readonly EditorSession _session;
    private IEditorViewRegistration? _formRegistration;
    private IEditorViewRegistration? _timelineRegistration;
    private long _renderedStateRevision = -1;
    private readonly Func<bool> _confirmDiscardChanges;
    private readonly TimelineControl _timeline = new()
    {
        Dock = DockStyle.Fill,
        MinimumSize = new Size(0, 220),
    };
    private readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Bottom, Height = 90 };
    private readonly Label _movementReadoutContext = CreateReadoutLabel(ContentAlignment.MiddleLeft);
    private readonly Label _incomingRelation = CreateReadoutLabel(ContentAlignment.MiddleLeft);
    private readonly Label _outgoingRelation = CreateReadoutLabel(ContentAlignment.MiddleLeft);
    private readonly Label _incomingDuration = CreateReadoutLabel(ContentAlignment.MiddleRight);
    private readonly Label _incomingDistance = CreateReadoutLabel(ContentAlignment.MiddleRight);
    private readonly Label _incomingSpeed = CreateReadoutLabel(ContentAlignment.MiddleRight);
    private readonly Label _outgoingDuration = CreateReadoutLabel(ContentAlignment.MiddleRight);
    private readonly Label _outgoingDistance = CreateReadoutLabel(ContentAlignment.MiddleRight);
    private readonly Label _outgoingSpeed = CreateReadoutLabel(ContentAlignment.MiddleRight);
    private readonly SegmentSpeedLegend _speedLegend = new() { Dock = DockStyle.Fill, MinimumSize = new Size(220, 0) };

    private readonly TextBox _videoPathBox = new() { ReadOnly = true };
    private readonly TextBox _scriptPathBox = new() { ReadOnly = true };
    private readonly TextBox _pipeBox = new() { Width = 220 };
    private readonly Button _launchButton = new() { Text = "Launch mpv" };
    private readonly Button _attachButton = new() { Text = "Attach" };
    private readonly Button _playPauseButton = new() { Text = "Play", Enabled = false };
    private readonly Label _timeLabel = new() { AutoSize = true, Text = "0.000 / 0.000 s", MinimumSize = new Size(140, 0) };
    private readonly NumericUpDown _speedInput = new()
    {
        Minimum = 0.10m,
        Maximum = 5.00m,
        DecimalPlaces = 2,
        Increment = 0.05m,
        Value = 1.00m,
        Width = 75,
        Enabled = false,
        AccessibleName = "Playback speed multiplier",
    };
    private readonly Button _resetSpeedButton = new() { Text = "1x", AutoSize = true, Enabled = false, AccessibleName = "Reset playback speed to normal" };
    private readonly Label _speedLabel = new() { AutoSize = true, Text = "Player rate: unknown", MinimumSize = new Size(140, 0), Margin = new Padding(6, 8, 3, 0) };
    private readonly Label _keypadModeLabel = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(12, 8, 3, 0), AccessibleName = "Keypad playback mode" };
    private readonly TrackBar _zoomSlider = new() { Minimum = 5, Maximum = 2000, TickStyle = TickStyle.None, Value = 100 };
    private readonly Button _centerPlayheadButton = new() { Text = "Center Playhead", AutoSize = true, AccessibleDescription = "Center the current playhead and resume timeline follow." };

    private readonly Button _back10SButton = new() { Text = "◀◀ 10s", Enabled = false };
    private readonly Button _back1SButton = new() { Text = "◀ 1s", Enabled = false };
    private readonly Button _backFrameButton = new() { Text = "◀ frame", Enabled = false };
    private readonly Button _forwardFrameButton = new() { Text = "frame ▶", Enabled = false };
    private readonly Button _forward1SButton = new() { Text = "1s ▶", Enabled = false };
    private readonly Button _forward10SButton = new() { Text = "10s ▶▶", Enabled = false };
    private readonly Button _previousPointButton = new() { Text = "Previous point", AutoSize = true, Enabled = false };
    private readonly Button _selectedPointButton = new() { Text = "Selected point", AutoSize = true, Enabled = false };
    private readonly Button _nextPointButton = new() { Text = "Next point", AutoSize = true, Enabled = false };

    private bool _isClosing;
    private bool _syncingZoom;
    private bool _syncingSpeed;
    private double? _observedPlaybackSpeed;
    private KeypadPlaybackDirection _keypadPlaybackDirection = KeypadPlaybackDirection.Forward;
    private KeypadSpeedMode _keypadSpeedMode = KeypadSpeedMode.WholeNumber;
    private TimelineWheelFilter? _wheelFilter;
    private PatternInsertionDialog? _patternDialog;

    public MainForm() : this(EditorSettings.Load())
    {
    }

    internal MainForm(EditorSettings settings) : this(settings, new EditorApplication().CreateSession()) { }

    internal MainForm(EditorSettings settings, Func<bool>? confirmDiscardChanges)
        : this(settings, new EditorApplication().CreateSession(), confirmDiscardChanges) { }

    internal MainForm(EditorSettings settings, EditorSession session, Func<bool>? confirmDiscardChanges = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _timeline.ConfigureSpeedColoring(
            _settings.SpeedColoringEnabled,
            _settings.SpeedScaleMode,
            _settings.ManualSpeedMinimumPpS,
            _settings.ManualSpeedMaximumPpS);
        _confirmDiscardChanges = confirmDiscardChanges ?? ConfirmDiscardChangesFromUser;
        Text = "ScriptSyncPilot – Funscript Editor";
        Width = 1100;
        Height = 850;

        _videoPathBox.Text = _settings.LastVideoPath;
        _pipeBox.Text = _settings.MpvIpcPipe;

        Controls.Add(_timeline);
        Controls.Add(BuildTimelineFooter());
        Controls.Add(BuildZoomBar());
        Controls.Add(BuildTransportBar());
        Controls.Add(BuildFilesBar());
        Controls.Add(_log);
        Controls.Add(BuildMenu());

        KeyPreview = true;
        KeyDown += OnFormKeyDown;

        _timeline.SeekRequested += seconds => _session.Dispatch(new SeekPlaybackCommand(seconds, _session.State.Playback.Generation));
        _timeline.KeypadKeyRequested += key => _session.Dispatch(new KeypadInputCommand(key, _session.State.Playback.Generation));
        _timeline.PlayPauseRequested += (_, _) => _session.Dispatch(new TogglePlaybackCommand(_session.State.Playback.Generation));
        _centerPlayheadButton.Click += (_, _) => _timeline.CenterPlayhead();
        _timeline.MovementReadoutChanged += UpdateMovementReadout;
        _timeline.SpeedColorScaleChanged += (_, _) => UpdateSpeedLegend();
        UpdateSpeedLegend();
        _timeline.ZoomChanged += (_, _) => SyncZoomSlider();
        _zoomSlider.ValueChanged += (_, _) =>
        {
            if (!_syncingZoom) _timeline.PixelsPerSecond = _zoomSlider.Value;
        };

        _wheelFilter = new TimelineWheelFilter(_timeline);
        Application.AddMessageFilter(_wheelFilter);

        _launchButton.Click += async (_, _) => await LaunchMpvAsync();
        _attachButton.Click += async (_, _) =>
        {
            if (_session.State.Commands.CanTransport)
                _session.Dispatch(new DetachPlaybackCommand(_session.State.Playback.Generation));
            else
                await AttachExistingAsync();
        };
        _playPauseButton.Click += (_, _) => _session.Dispatch(new TogglePlaybackCommand(_session.State.Playback.Generation));
        _speedInput.ValueChanged += async (_, _) =>
        {
            if (!_syncingSpeed)
            {
                _observedPlaybackSpeed = (double)_speedInput.Value;
                _session.Dispatch(new SetPlaybackSpeedCommand((double)_speedInput.Value, _session.State.Playback.Generation));
            }
        };
        _resetSpeedButton.Click += async (_, _) =>
        {
            _observedPlaybackSpeed = 1.0;
            _session.Dispatch(new SetPlaybackSpeedCommand(1.0, _session.State.Playback.Generation));
        };
        _back10SButton.Click += (_, _) => _session.Dispatch(new StepPlaybackCommand(-10, false, _session.State.Playback.Generation));
        _back1SButton.Click += (_, _) => _session.Dispatch(new StepPlaybackCommand(-1, false, _session.State.Playback.Generation));
        _backFrameButton.Click += (_, _) => _session.Dispatch(new StepPlaybackCommand(-1, true, _session.State.Playback.Generation));
        _forwardFrameButton.Click += (_, _) => _session.Dispatch(new StepPlaybackCommand(1, true, _session.State.Playback.Generation));
        _forward1SButton.Click += (_, _) => _session.Dispatch(new StepPlaybackCommand(1, false, _session.State.Playback.Generation));
        _forward10SButton.Click += (_, _) => _session.Dispatch(new StepPlaybackCommand(10, false, _session.State.Playback.Generation));
        _previousPointButton.Click += (_, _) => _session.Dispatch(new NavigateTimelineCommand(TimelineNavigationDirection.Previous));
        _selectedPointButton.Click += (_, _) => _session.Dispatch(new NavigateTimelineCommand(TimelineNavigationDirection.Selected));
        _nextPointButton.Click += (_, _) => _session.Dispatch(new NavigateTimelineCommand(TimelineNavigationDirection.Next));
        _timeline.NavigationAvailabilityChanged += (_, _) => UpdatePointNavigationButtons();
        UpdateKeypadModeIndicator();

        foreach (var button in new[] { _launchButton, _attachButton, _playPauseButton, _resetSpeedButton,
            _back10SButton, _back1SButton, _backFrameButton, _forwardFrameButton, _forward1SButton, _forward10SButton,
            _previousPointButton, _selectedPointButton, _nextPointButton })
            button.Click += (_, _) =>
            {
                if (!_isClosing && _timeline.CanFocus) _timeline.Focus();
            };

        _timeline.BindCommands(_session);
        _formRegistration = _session.RegisterView(this);
        _timelineRegistration = _session.RegisterView(_timeline);
        VisibleChanged += (_, _) => _formRegistration?.SetVisible(Visible);
        _timeline.VisibleChanged += (_, _) => _timelineRegistration?.SetVisible(_timeline.Visible);
        _session.CommandRequested += OnEditorCommandRequested;
        _session.PlaybackAttached += OnPlaybackAttached;
        _session.PlaybackDisconnected += OnPlaybackDisconnected;
        _session.PlaybackFailed += OnPlaybackFailed;
        _timeline.RenderState(_session.State);
        if (_settings.LastScriptPath.Length > 0 && File.Exists(_settings.LastScriptPath))
        {
            var startupDocument = _session.OpenDocument(_settings.LastScriptPath, DocumentPromptAnswer.DiscardChanges);
            if (startupDocument.Status == DocumentOperationStatus.Failed)
                MessageBox.Show(this, startupDocument.Error?.Message ?? "The funscript could not be opened.",
                    "Could not open funscript", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        _session.PublishState(documentChanged: true);

        FormClosing += (_, e) =>
        {
            if (_session.RequestClose() == DocumentAdmission.RequiresDiscardConfirmation)
            {
                var answer = ConfirmDiscardChanges()
                    ? DocumentPromptAnswer.DiscardChanges
                    : DocumentPromptAnswer.KeepEditing;
                if (!_session.ResolveClose(answer)) { e.Cancel = true; return; }
            }
            _isClosing = true;
            _settings.LastVideoPath = _videoPathBox.Text;
            _settings.MpvIpcPipe = _pipeBox.Text;
            _settings.SpeedColoringEnabled = _timeline.SpeedColoringEnabled;
            _settings.SpeedScaleMode = _timeline.SpeedScaleMode;
            _settings.ManualSpeedMinimumPpS = _timeline.ManualSpeedColorRange.Minimum;
            _settings.ManualSpeedMaximumPpS = _timeline.ManualSpeedColorRange.Maximum;
            if (_session.State.Document.Path is { } scriptPath) _settings.LastScriptPath = scriptPath;
            _settings.Save();
            if (_wheelFilter is not null) Application.RemoveMessageFilter(_wheelFilter);
            ShutdownPlayback();
        };

        MouseDown += (_, _) => _timeline.Focus();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _formRegistration?.Dispose();
            _timelineRegistration?.Dispose();
            _session.CommandRequested -= OnEditorCommandRequested;
            _session.PlaybackAttached -= OnPlaybackAttached;
            _session.PlaybackDisconnected -= OnPlaybackDisconnected;
            _session.PlaybackFailed -= OnPlaybackFailed;
            _session.Dispose();
        }
        base.Dispose(disposing);
    }

    private void OnEditorCommandRequested(EditorCommand command)
    {
        switch (command)
        {
            case KeypadInputCommand keypad: OnKeypadKeyRequested(keypad.Key); break;
            case NavigateTimelineCommand { Direction: TimelineNavigationDirection.Previous }: _timeline.NavigateToPreviousAction(); break;
            case NavigateTimelineCommand { Direction: TimelineNavigationDirection.Selected }: _timeline.NavigateToSelectedAction(); break;
            case NavigateTimelineCommand { Direction: TimelineNavigationDirection.Next }: _timeline.NavigateToNextAction(); break;
        }
    }

    private void OnPlaybackAttached(MpvSession session)
    {
        Log($"Attached to mpv IPC pipe '{_pipeBox.Text}'.");
    }

    private void OnPlaybackDisconnected(MpvSession session)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            if (!_session.IsCurrentPlayback(session)) return;
            Log($"mpv disconnected ('{_session.State.Playback.Endpoint}').");
            _session.Dispatch(new StopPlaybackCommand(_session.State.Playback.Generation));
        });
    }

    private void OnPlaybackFailed(string message)
    {
        if (IsDisposed) return;
        if (!IsHandleCreated || InvokeRequired)
        {
            if (IsHandleCreated) BeginInvoke(() => Log(message));
            else AppLog.Write(message);
            return;
        }
        Log(message);
    }

    private Control BuildMenu()
    {
        var menu = new MenuStrip();
        var file = new ToolStripMenuItem("File");
        file.DropDownItems.Add(new ToolStripMenuItem("New Funscript", null, (_, _) => RequestNewDocument())
        {
            ShortcutKeys = Keys.Control | Keys.N,
        });
        file.DropDownItems.Add(new ToolStripMenuItem("Open Funscript…", null, (_, _) => RequestOpenDocument())
        {
            ShortcutKeys = Keys.Control | Keys.O,
        });
        file.DropDownItems.Add(new ToolStripMenuItem("Save Funscript", null, (_, _) => RequestSaveDocument(false))
        {
            ShortcutKeys = Keys.Control | Keys.S,
        });
        file.DropDownItems.Add("Save Funscript As…", null, (_, _) => RequestSaveDocument(true));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add("Open Video…", null, (_, _) => OpenVideo());
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add("Exit", null, (_, _) => Close());
        menu.Items.Add(file);

        var edit = new ToolStripMenuItem("Edit");
        var undo = new ToolStripMenuItem("Undo", null, (_, _) => _session.Dispatch(new UndoTimelineCommand(_session.DocumentRevision))) { ShortcutKeys = Keys.Control | Keys.Z };
        var redo = new ToolStripMenuItem("Redo", null, (_, _) => _session.Dispatch(new RedoTimelineCommand(_session.DocumentRevision))) { ShortcutKeys = Keys.Control | Keys.Y };
        edit.DropDownOpening += (_, _) =>
        {
            undo.Enabled = _session.State.SelectionHistory.CanUndo;
            redo.Enabled = _session.State.SelectionHistory.CanRedo;
        };
        // Shortcuts only fire on enabled items, so re-enable once the menu closes.
        edit.DropDownClosed += (_, _) => undo.Enabled = redo.Enabled = true;
        edit.DropDownItems.Add(undo);
        edit.DropDownItems.Add(redo);
        edit.DropDownItems.Add(new ToolStripSeparator());
        edit.DropDownItems.Add("Insert Pattern…", null, (_, _) => InsertPattern());
        edit.DropDownItems.Add(new ToolStripSeparator());
        edit.DropDownItems.Add("Movement Speed Preferences…", null, (_, _) => OpenMovementSpeedPreferences());
        menu.Items.Add(edit);
        return menu;
    }

    private void OpenMovementSpeedPreferences()
    {
        using var dialog = new MovementSpeedPreferencesDialog(
            _timeline.SpeedColoringEnabled,
            _timeline.SpeedScaleMode,
            _timeline.ManualSpeedColorRange,
            _timeline.FittedSpeedColorRange,
            _session.State.Document.Actions,
            _session.State.Document.Path is not null);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        _timeline.ConfigureSpeedColoring(
            dialog.ColoringEnabled,
            dialog.ScaleMode,
            dialog.ManualMinimum,
            dialog.ManualMaximum);
    }

    private void UpdateSpeedLegend() =>
        _speedLegend.SetScale(_timeline.ActiveSpeedColorRange, _timeline.SpeedColoringEnabled);

    private void InsertPattern()
    {
        if (_patternDialog is { IsDisposed: false })
        {
            _patternDialog.Activate();
            return;
        }

        _patternDialog = new PatternInsertionDialog(
            () => _timeline.PlayheadSeconds,
            () => _session.State.Document.Actions,
            _settings,
            ApplyPattern,
            OnPatternDialogKeyDown,
            MovePlayheadTo,
            _timeline.SetPatternPreview,
            _timeline.SetPatternPreviewRange);
        _patternDialog.FormClosed += (_, _) =>
        {
            _patternDialog = null;
            if (!IsDisposed && _timeline.CanFocus) _timeline.Focus();
        };
        _patternDialog.Show(this);
    }

    private bool ApplyPattern(GeneratedPattern generated)
    {
        var document = _session.State.Document;
        PatternInsertionPlan plan;
        try
        {
            plan = PatternInsertionPlan.Create(document.Actions, generated);
        }
        catch (ArgumentException ex)
        {
            var guidance = ex.ParamName == "existingActions"
                ? "Fix the loaded funscript so timestamps are non-negative and unique, and positions are between 0 and 100, then reload it and retry."
                : "Check the pattern settings, generate a new preview, and retry.";
            MessageBox.Show((IWin32Window?)_patternDialog ?? this,
                $"{ex.Message}\n\n{guidance}\n\nNo changes were made.",
                "Could not insert pattern", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        var choice = PatternConflictChoice.Merge;
        var mergeChoice = PatternMergeChoice.KeepExisting;
        if (plan.HasConflicts)
        {
            using var conflictDialog = new PatternConflictDialog(plan, _settings);
            if (conflictDialog.ShowDialog((IWin32Window?)_patternDialog ?? this) != DialogResult.OK) return false;
            choice = conflictDialog.Choice;
            mergeChoice = conflictDialog.MergeChoice;
        }

        var candidate = plan.Resolve(choice, mergeChoice);
        _session.Dispatch(new ReplaceTimelineActionsCommand(candidate.Actions, document.Revision));
        return true;
    }

    private Control BuildFilesBar()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, AutoSize = true, Padding = new Padding(6) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        void AddRow(string label, Control field, Control buttons)
        {
            var row = layout.RowCount++;
            layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 3) }, 0, row);
            field.Dock = DockStyle.Fill;
            layout.Controls.Add(field, 1, row);
            layout.Controls.Add(buttons, 2, row);
        }

        var openVideo = new Button { Text = "Open…", AutoSize = true };
        openVideo.Click += (_, _) => OpenVideo();
        var videoButtons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
        videoButtons.Controls.Add(openVideo);

        var openScript = new Button { Text = "Open…", AutoSize = true };
        openScript.Click += (_, _) => RequestOpenDocument();
        var newScript = new Button { Text = "New", AutoSize = true };
        newScript.Click += (_, _) => RequestNewDocument();
        var saveScript = new Button { Text = "Save", AutoSize = true };
        saveScript.Click += (_, _) => RequestSaveDocument(false);
        var saveScriptAs = new Button { Text = "Save As…", AutoSize = true };
        saveScriptAs.Click += (_, _) => RequestSaveDocument(true);
        var scriptButtons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
        scriptButtons.Controls.Add(newScript);
        scriptButtons.Controls.Add(openScript);
        scriptButtons.Controls.Add(saveScript);
        scriptButtons.Controls.Add(saveScriptAs);

        AddRow("Video", _videoPathBox, videoButtons);
        AddRow("Funscript", _scriptPathBox, scriptButtons);
        return layout;
    }

    private Control BuildTransportBar()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6), FlowDirection = FlowDirection.LeftToRight };
        bar.Controls.Add(_launchButton);
        bar.Controls.Add(new Label { Text = "  mpv IPC pipe:", AutoSize = true, Margin = new Padding(12, 8, 3, 0) });
        bar.Controls.Add(_pipeBox);
        bar.Controls.Add(_attachButton);
        bar.Controls.Add(_timeLabel);
        var speedControls = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        speedControls.Controls.Add(new Label { Text = "Speed (x)", AutoSize = true, Margin = new Padding(12, 8, 3, 0) });
        speedControls.Controls.Add(_speedInput);
        speedControls.Controls.Add(_resetSpeedButton);
        speedControls.Controls.Add(_speedLabel);
        speedControls.Controls.Add(_keypadModeLabel);
        speedControls.Controls.Add(new Label
        {
            Text = "  Shortcuts: Up/Down = speed",
            AutoSize = true,
            Margin = new Padding(12, 8, 3, 0),
            ForeColor = SystemColors.GrayText,
        });
        bar.Controls.Add(speedControls);
        return bar;
    }

    private void UpdateKeypadModeIndicator()
    {
        var direction = _keypadPlaybackDirection == KeypadPlaybackDirection.Forward ? "forward" : "backward";
        var mode = _keypadSpeedMode == KeypadSpeedMode.WholeNumber ? "whole" : "fraction";
        _keypadModeLabel.Text = $"  Keypad: {direction}, {mode}";
    }

    private void OnKeypadKeyRequested(Keys key)
    {
        switch (key)
        {
            case Keys.Multiply:
                _ = SetKeypadDirectionAsync(KeypadPlaybackDirection.Forward);
                break;
            case Keys.Divide:
                _ = SetKeypadDirectionAsync(KeypadPlaybackDirection.Backward);
                break;
            case Keys.Add:
                _keypadSpeedMode = KeypadSpeedMode.WholeNumber;
                break;
            case Keys.Subtract:
                _keypadSpeedMode = KeypadSpeedMode.Fractional;
                break;
            default:
                if (key is >= Keys.NumPad0 and <= Keys.NumPad9)
                    _ = ApplyKeypadSpeedAsync((int)key - (int)Keys.NumPad0);
                return;
        }

        UpdateKeypadModeIndicator();
    }

    private async Task SetKeypadDirectionAsync(KeypadPlaybackDirection direction)
    {
        if (!_session.State.Commands.CanChangeSpeed || !_speedInput.Enabled) return;
        if (!await SetPlaybackDirectionAsync(direction == KeypadPlaybackDirection.Forward)) return;
        _keypadPlaybackDirection = direction;
        UpdateKeypadModeIndicator();
    }

    private async Task ApplyKeypadSpeedAsync(int digit)
    {
        if (!_session.State.Commands.CanChangeSpeed || !_speedInput.Enabled || digit is < 0 or > 9) return;

        if (_keypadSpeedMode == KeypadSpeedMode.WholeNumber
            && (digit < 1 || digit > Math.Floor((double)_speedInput.Maximum)))
            return;

        if (!TryMapKeypadSpeed(digit, _keypadSpeedMode == KeypadSpeedMode.WholeNumber,
                _speedInput.Minimum, _speedInput.Maximum, _speedInput.DecimalPlaces, out var speed))
            return;

        _session.Dispatch(new SetDirectionAndQueueSpeedCommand(
            _keypadPlaybackDirection == KeypadPlaybackDirection.Forward,
            speed,
            _session.State.Playback.Generation));
    }

    internal static bool TryMapKeypadSpeed(
        int digit,
        bool wholeNumberMode,
        decimal minimum,
        decimal maximum,
        int decimalPlaces,
        out decimal speed)
    {
        speed = digit == 0 ? 1.0m : wholeNumberMode ? digit : digit / 10m;
        if (digit is < 0 or > 9 || (wholeNumberMode && digit > Math.Floor((double)maximum)))
        {
            speed = 0;
            return false;
        }

        speed = decimal.Round(Math.Clamp(speed, minimum, maximum), decimalPlaces);
        return true;
    }

    private Control BuildTimelineFooter()
    {
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var row = 0; row < footer.RowCount; row++)
            footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footer.Controls.Add(BuildSegmentSpeedReadoutBar(), 0, 0);
        footer.Controls.Add(BuildStepBar(), 0, 1);
        footer.Controls.Add(BuildPointNavigationBar(), 0, 2);
        return footer;
    }

    private Control BuildSegmentSpeedReadoutBar()
    {
        var height = _movementReadoutContext.Font.Height * 4 + 8;
        var bar = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = height,
            MinimumSize = new Size(0, height),
            Margin = new Padding(0),
        };
        var contents = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        contents.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        contents.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        contents.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var readout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 4,
            Margin = new Padding(0),
            Padding = new Padding(6, 2, 6, 2),
        };
        readout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        readout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        readout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 23));
        readout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27));
        for (var row = 0; row < readout.RowCount; row++)
            readout.RowStyles.Add(new RowStyle(SizeType.Percent, 25));

        _movementReadoutContext.Margin = new Padding(3, 0, 3, 0);
        readout.Controls.Add(_movementReadoutContext, 0, 0);
        readout.SetColumnSpan(_movementReadoutContext, 4);
        AddReadoutHeader(readout, "Segment", 0, 1);
        AddReadoutHeader(readout, "Time", 1, 1);
        AddReadoutHeader(readout, "Value", 2, 1);
        AddReadoutHeader(readout, "Speed", 3, 1);
        AddReadoutCell(readout, _incomingRelation, 0, 2, "Incoming");
        AddReadoutCell(readout, _incomingDuration, 1, 2);
        AddReadoutCell(readout, _incomingDistance, 2, 2);
        AddReadoutCell(readout, _incomingSpeed, 3, 2);
        AddReadoutCell(readout, _outgoingRelation, 0, 3, "Outgoing");
        AddReadoutCell(readout, _outgoingDuration, 1, 3);
        AddReadoutCell(readout, _outgoingDistance, 2, 3);
        AddReadoutCell(readout, _outgoingSpeed, 3, 3);
        contents.Controls.Add(readout, 0, 0);
        contents.Controls.Add(_speedLegend, 1, 0);
        bar.Controls.Add(contents);
        ClearMovementReadout();
        return bar;
    }

    private void UpdateMovementReadout(TimelineMovementReadout? readout)
    {
        if (readout is not { } value)
        {
            ClearMovementReadout();
            return;
        }

        if (value.Kind == TimelineMovementReadoutKind.Segment && value.Segment is { } segment)
        {
            _movementReadoutContext.Text = "Hovered segment · script average at 1x";
            _incomingRelation.Text = "Segment";
            _outgoingRelation.Text = "";
            SetMeasurement(_incomingDuration, _incomingDistance, _incomingSpeed, true, segment);
            ClearMeasurement(_outgoingDuration, _outgoingDistance, _outgoingSpeed);
            return;
        }

        if (value.Kind is TimelineMovementReadoutKind.Point or TimelineMovementReadoutKind.ValueBarPreview
            && value.PointAction is { } point)
        {
            var at = point.At.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var position = point.Pos.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var context = value.Kind == TimelineMovementReadoutKind.ValueBarPreview
                ? "Value preview"
                : "Point";
            _movementReadoutContext.Text = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{0} at {1} ms · {2} pp · script average at 1x", context, at, position);
            SetMeasurement(_incomingDuration, _incomingDistance, _incomingSpeed,
                value.HasIncomingSegment, value.IncomingSegment);
            SetMeasurement(_outgoingDuration, _outgoingDistance, _outgoingSpeed,
                value.HasOutgoingSegment, value.OutgoingSegment);
        }
    }

    private static Label CreateReadoutLabel(ContentAlignment alignment) => new()
    {
        AutoSize = false,
        Dock = DockStyle.Fill,
        ForeColor = SystemColors.ControlText,
        TextAlign = alignment,
        Margin = new Padding(3, 0, 3, 0),
        AutoEllipsis = true,
    };

    private static void AddReadoutHeader(TableLayoutPanel readout, string text, int column, int row)
    {
        var header = CreateReadoutLabel(column == 0 ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleRight);
        header.Text = text;
        header.ForeColor = SystemColors.GrayText;
        header.Font = new Font(header.Font, FontStyle.Bold);
        AddReadoutCell(readout, header, column, row);
    }

    private static void AddReadoutCell(TableLayoutPanel readout, Control control, int column, int row, string? text = null)
    {
        if (text is not null && control is Label label) label.Text = text;
        readout.Controls.Add(control, column, row);
    }

    private void ClearMovementReadout()
    {
        _movementReadoutContext.Text = "Movement speed: hover over a segment or point";
        _incomingRelation.Text = "Incoming";
        _outgoingRelation.Text = "Outgoing";
        ClearMeasurement(_incomingDuration, _incomingDistance, _incomingSpeed);
        ClearMeasurement(_outgoingDuration, _outgoingDistance, _outgoingSpeed);
    }

    private static void ClearMeasurement(Label duration, Label distance, Label speed)
    {
        duration.Text = "—";
        distance.Text = "—";
        speed.Text = "—";
        duration.AccessibleDescription = distance.AccessibleDescription = speed.AccessibleDescription = null;
    }

    private void SetMeasurement(Label duration, Label distance, Label speed, bool exists, SegmentSpeed? measurement)
    {
        if (!exists)
        {
            ClearMeasurement(duration, distance, speed);
            speed.Text = "No segment";
            return;
        }

        if (measurement is not { } value)
        {
            ClearMeasurement(duration, distance, speed);
            speed.Text = "Invalid timing";
            return;
        }

        duration.Text = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} ms", value.ElapsedMilliseconds);
        distance.Text = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} pp", value.DistancePercentagePoints);
        if (value.AveragePercentagePointsPerSecond is not { } speedValue)
        {
            speed.Text = "Invalid timing";
            speed.AccessibleDescription = null;
            return;
        }

        var capNote = _timeline.MapSpeedColor(value)?.Clamp switch
        {
            SegmentSpeedClamp.High => " · capped high",
            SegmentSpeedClamp.Low => " · capped low",
            _ => "",
        };
        speed.Text = string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "{0:0.0} pp/s{1}", speedValue, capNote);
        speed.AccessibleDescription = speed.Text;
    }

    private Control BuildZoomBar()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 4, RowCount = 1, AutoSize = true, Padding = new Padding(6, 0, 6, 0) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label { Text = "Zoom", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 12, 6, 3) }, 0, 0);
        _zoomSlider.Dock = DockStyle.Fill;
        layout.Controls.Add(_zoomSlider, 1, 0);

        _centerPlayheadButton.Margin = new Padding(6, 8, 3, 3);
        layout.Controls.Add(_centerPlayheadButton, 2, 0);
        var fit = new Button { Text = "Fit All", AutoSize = true, Margin = new Padding(6, 8, 3, 3) };
        fit.Click += (_, _) => _timeline.ZoomToFit();
        layout.Controls.Add(fit, 3, 0);
        return layout;
    }

    // The fit-to-window zoom is the slider's floor, and it moves with the duration and the window width.
    private void SyncZoomSlider()
    {
        _syncingZoom = true;
        var min = Math.Max(1, (int)Math.Ceiling(_timeline.MinPixelsPerSecond));
        var max = Math.Max(min + 1, (int)Math.Ceiling(_timeline.MaxPixelsPerSecond));
        _zoomSlider.Maximum = max;
        _zoomSlider.Minimum = min;
        _zoomSlider.Value = (int)Math.Clamp(Math.Round(_timeline.PixelsPerSecond), min, max);
        _syncingZoom = false;
    }

    private Control BuildStepBar()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 0, 6, 6), FlowDirection = FlowDirection.LeftToRight };
        bar.Controls.Add(_back10SButton);
        bar.Controls.Add(_back1SButton);
        bar.Controls.Add(_backFrameButton);
        bar.Controls.Add(_playPauseButton);
        bar.Controls.Add(_forwardFrameButton);
        bar.Controls.Add(_forward1SButton);
        bar.Controls.Add(_forward10SButton);
        bar.Controls.Add(new Label
        {
            Text = "  Shortcuts: Left/Right = frame, Shift = 1s, Ctrl = 10s",
            AutoSize = true,
            Margin = new Padding(12, 8, 3, 0),
            ForeColor = SystemColors.GrayText,
        });
        return bar;
    }

    private Control BuildPointNavigationBar()
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(6, 0, 6, 6),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
        };
        bar.Controls.Add(_previousPointButton);
        bar.Controls.Add(_selectedPointButton);
        bar.Controls.Add(_nextPointButton);
        bar.Controls.Add(new Label
        {
            Text = "  Shortcuts: Ctrl+Up = previous, Ctrl+Down = next, Ctrl+Enter = selected",
            AutoSize = true,
            Margin = new Padding(12, 8, 3, 0),
            ForeColor = SystemColors.GrayText,
        });
        return bar;
    }

    private void UpdatePointNavigationButtons()
    {
        _previousPointButton.Enabled = _timeline.CanNavigateToPreviousAction;
        _selectedPointButton.Enabled = _timeline.CanNavigateToSelectedAction;
        _nextPointButton.Enabled = _timeline.CanNavigateToNextAction;
    }

    private void Log(string message)
    {
        AppLog.Write(message);
        if (_log.IsDisposed) return;
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
    }

    void IEditorSessionView.RenderState(EditorSessionState state) => RenderState(state);

    private void RenderState(EditorSessionState state)
    {
        if (IsDisposed || state.Revision < _renderedStateRevision) return;
        _renderedStateRevision = state.Revision;
        _scriptPathBox.Text = state.Document.Path ?? "";
        Text = $"ScriptSyncPilot – Funscript Editor – {(state.Document.Path is null ? "untitled" : Path.GetFileName(state.Document.Path))}{(state.SelectionHistory.IsDirty ? " *" : "")}";
        var playback = state.Playback;
        var canTransport = state.Commands.CanTransport;
        _attachButton.Text = canTransport ? "Detach" : "Attach";
        _launchButton.Enabled = !_isClosing && !playback.IsTransitioning;
        _attachButton.Enabled = !_isClosing && !playback.IsTransitioning;
        _playPauseButton.Enabled = canTransport;
        if (canTransport) _playPauseButton.Text = playback.IsPaused ? "Play" : "Pause";
        _back10SButton.Enabled = canTransport;
        _back1SButton.Enabled = canTransport;
        _backFrameButton.Enabled = canTransport;
        _forwardFrameButton.Enabled = canTransport;
        _forward1SButton.Enabled = canTransport;
        _forward10SButton.Enabled = canTransport;
        if (canTransport)
            _timeLabel.Text = $"{playback.PositionSeconds:0.000} / {playback.DurationSeconds:0.000} s";
        _syncingSpeed = true;
        try
        {
            if (playback.Speed is { } speed)
            {
                _observedPlaybackSpeed = speed;
                _speedInput.Value = decimal.Round((decimal)Math.Clamp(speed,
                    (double)_speedInput.Minimum, (double)_speedInput.Maximum), _speedInput.DecimalPlaces);
                _speedLabel.Text = $"Player rate: {speed:G}x";
                _speedInput.Enabled = canTransport;
                _resetSpeedButton.Enabled = canTransport;
            }
            else
            {
                _observedPlaybackSpeed = null;
                _speedInput.Value = 1.00m;
                _speedLabel.Text = "Player rate: unknown";
                _speedInput.Enabled = false;
                _resetSpeedButton.Enabled = false;
            }
        }
        finally { _syncingSpeed = false; }
        UpdatePointNavigationButtons();
    }

    private bool ConfirmDiscardChanges() => _confirmDiscardChanges();

    private bool ConfirmDiscardChangesFromUser() =>
        MessageBox.Show(this, "Discard unsaved changes?", "ScriptSyncPilot", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;

    private void RequestNewDocument()
    {
        var answer = GetDocumentPromptAnswer(_session.RequestDocumentReplacement());
        if (!_session.NewDocument(answer).Succeeded) return;
        _patternDialog?.InvalidatePreview();
    }

    private void RequestOpenDocument()
    {
        var answer = GetDocumentPromptAnswer(_session.RequestDocumentReplacement());
        if (answer == DocumentPromptAnswer.KeepEditing) return;
        using var dlg = new OpenFileDialog { Filter = "Funscript|*.funscript;*.json|All files|*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var result = _session.OpenDocument(dlg.FileName, answer);
        if (result.Status == DocumentOperationStatus.Failed)
        {
            MessageBox.Show(this, result.Error?.Message ?? "The funscript could not be opened.",
                "Could not open funscript", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (!result.Succeeded) return;
        _patternDialog?.InvalidatePreview();
        Log($"Loaded funscript with {_session.State.Document.Actions.Count} actions from {dlg.FileName}.");
    }

    private void RequestSaveDocument(bool forcePickPath)
    {
        var path = _session.State.Document.Path;
        if (forcePickPath || path is null)
        {
            using var dlg = new SaveFileDialog { Filter = "Funscript|*.funscript", FileName = path ?? "script.funscript" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            path = dlg.FileName;
        }

        var result = _session.SaveDocument(path);
        if (result.Status == DocumentOperationStatus.Failed)
        {
            MessageBox.Show(this, result.Error?.Message ?? "The funscript could not be saved.",
                "Could not save funscript", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (result.Status == DocumentOperationStatus.Stale)
        {
            MessageBox.Show(this, "The document changed while it was being saved. Save it again to persist the latest changes.",
                "Document changed", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!result.Succeeded) return;
        Log($"Saved {_session.State.Document.Actions.Count} actions to {path}.");
    }

    private DocumentPromptAnswer GetDocumentPromptAnswer(DocumentAdmission admission) =>
        admission != DocumentAdmission.RequiresDiscardConfirmation || ConfirmDiscardChanges()
            ? DocumentPromptAnswer.DiscardChanges
            : DocumentPromptAnswer.KeepEditing;

    private void OpenVideo()
    {
        using var dlg = new OpenFileDialog { Filter = "Video files|*.mp4;*.mkv;*.webm;*.avi;*.mov|All files|*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _videoPathBox.Text = dlg.FileName;
    }

    private Task LaunchMpvAsync()
    {
        if (string.IsNullOrWhiteSpace(_videoPathBox.Text))
        {
            MessageBox.Show(this, "Pick a video first.", "ScriptSyncPilot");
            return Task.CompletedTask;
        }

        var pipe = $@"\\.\pipe\ssp-funscript-editor-{Environment.ProcessId}";
        _pipeBox.Text = pipe;
        _session.Dispatch(new LaunchPlaybackCommand(_settings.MpvPath, _videoPathBox.Text, pipe,
            _session.State.Playback.Generation));
        return Task.CompletedTask;
    }

    private Task AttachExistingAsync()
    {
        _session.Dispatch(new AttachPlaybackCommand(_pipeBox.Text, _session.State.Playback.Generation));
        return Task.CompletedTask;
    }

    // Relative seek by whole seconds (positive or negative); single-frame steps go through StepFrameAsync.
    private void OnFormKeyDown(object? sender, KeyEventArgs e)
    {
        // Playback stepping belongs to the timeline context. Let text fields,
        // numeric inputs, sliders, and other focused controls handle their own keys.
        if (!_timeline.Focused) return;
        switch (e.KeyCode)
        {
            case Keys.Left when e.Control && _session.State.Commands.CanTransport:
                _session.Dispatch(new StepPlaybackCommand(-10, false, _session.State.Playback.Generation));
                break;
            case Keys.Right when e.Control && _session.State.Commands.CanTransport:
                _session.Dispatch(new StepPlaybackCommand(10, false, _session.State.Playback.Generation));
                break;
            case Keys.Left when e.Shift && _session.State.Commands.CanTransport:
                _session.Dispatch(new StepPlaybackCommand(-1, false, _session.State.Playback.Generation));
                break;
            case Keys.Right when e.Shift && _session.State.Commands.CanTransport:
                _session.Dispatch(new StepPlaybackCommand(1, false, _session.State.Playback.Generation));
                break;
            case Keys.Left when _session.State.Commands.CanTransport:
                _session.Dispatch(new StepPlaybackCommand(-1, true, _session.State.Playback.Generation));
                break;
            case Keys.Right when _session.State.Commands.CanTransport:
                _session.Dispatch(new StepPlaybackCommand(1, true, _session.State.Playback.Generation));
                break;
            case Keys.Up:
                if (e.Modifiers != Keys.None) return;
                _ = AdjustPlaybackSpeedAsync(direction: 1);
                break;
            case Keys.Down:
                if (e.Modifiers != Keys.None) return;
                _ = AdjustPlaybackSpeedAsync(direction: -1);
                break;
            default:
                return;
        }
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    private Task AdjustPlaybackSpeedAsync(int direction)
    {
        if (!_session.State.Commands.CanChangeSpeed || !_speedInput.Enabled || direction is not (-1 or 1))
            return Task.CompletedTask;

        var current = _session.State.Playback.PendingKeyboardSpeed
            ?? (_observedPlaybackSpeed is { } observed
                ? decimal.Round((decimal)observed, _speedInput.DecimalPlaces)
                : _speedInput.Value);
        if ((current > _speedInput.Maximum && direction > 0)
            || (current < _speedInput.Minimum && direction < 0))
            return Task.CompletedTask;
        if (!TryCalculateKeyboardSpeed(current, direction, _speedInput.Increment,
                _speedInput.Minimum, _speedInput.Maximum, _speedInput.DecimalPlaces, out var clamped))
            return Task.CompletedTask;

        _session.Dispatch(new QueueKeyboardSpeedCommand(clamped, _session.State.Playback.Generation));
        return Task.CompletedTask;
    }

    private Task<bool> SetPlaybackDirectionAsync(bool forward)
    {
        if (_isClosing || !_session.State.Commands.CanChangeSpeed) return Task.FromResult(false);
        return Task.FromResult(_session.Dispatch(new SetPlaybackDirectionCommand(forward, _session.State.Playback.Generation)));
    }

    internal static bool TryCalculateKeyboardSpeed(
        decimal current,
        int direction,
        decimal increment,
        decimal minimum,
        decimal maximum,
        int decimalPlaces,
        out decimal target)
    {
        target = decimal.Round(current + direction * increment, decimalPlaces);
        target = Math.Clamp(target, minimum, maximum);
        return target != current;
    }

    private void OnPatternDialogKeyDown(KeyEventArgs e)
    {
        if (e.Control && !e.Alt && !e.Shift)
        {
            switch (e.KeyCode)
            {
                case Keys.N:
                    RequestNewDocument();
                    break;
                case Keys.O:
                    RequestOpenDocument();
                    break;
                case Keys.S:
                    RequestSaveDocument(false);
                    break;
                default:
                    return;
            }

            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
    }

    internal static async Task<bool> SendPlaybackSpeedAsync<TSession>(
        TSession session,
        Func<TSession, CancellationToken, Task> sendSpeed,
        CancellationToken cancellationToken,
        Func<TSession, bool> canReportFailure,
        Action<string> reportFailure)
    {
        try
        {
            await sendSpeed(session, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or ArgumentException)
        {
            if (canReportFailure(session)) reportFailure($"Speed change failed: {ex.Message}");
            return false;
        }
    }

    internal static void ApplySpeedUpdateIfCurrentSession(
        object? activeSession,
        object updateSession,
        bool isClosing,
        Action applyUpdate)
    {
        if (!isClosing && ReferenceEquals(activeSession, updateSession))
            applyUpdate();
    }

    private void OnSeekRequested(double seconds)
    {
        _session.Dispatch(new SeekPlaybackCommand(seconds, _session.State.Playback.Generation));
    }

    private void MovePlayheadTo(double seconds)
    {
        _timeline.SetPlayheadAtFollowAnchor(seconds);
        OnSeekRequested(seconds);
    }

    private void ShutdownPlayback(bool terminateOwnedMpv = true)
    {
        if (terminateOwnedMpv) _session.Dispatch(new StopPlaybackCommand(_session.State.Playback.Generation));
        else _session.Dispatch(new DetachPlaybackCommand(_session.State.Playback.Generation));
    }

}
