using System.Diagnostics;
using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.FunscriptEditor;

/// <summary>
/// Standalone funscript editor: draw/drag points on a zoomable timeline track.
/// Optionally syncs playback with an mpv instance — either one this editor
/// launches for the loaded video, or an already-running one such as
/// VR-Flat-Player's, attached over its IPC pipe (see MpvSession).
/// </summary>
public sealed class MainForm : Form
{
    private static readonly string[] PresentationModeLabels = ["No SBS", "Left", "Right", "Top", "Bottom"];
    private enum KeypadPlaybackDirection { Forward, Backward }
    private enum KeypadSpeedMode { WholeNumber, Fractional }

    private const double SeekPositionToleranceSeconds = 0.0005;
    private const int PendingSeekVerificationDelayMs = 200;
    private const int PendingSeekVerificationTimeoutMs = 2500;
    private const int PendingSeekQueryTimeoutMs = 500;
    private const int PendingSeekRetryDelayMs = 150;

    private readonly EditorSettings _settings;
    private readonly Func<bool> _confirmDiscardChanges;
    private readonly TimelineControl _timeline = new()
    {
        Dock = DockStyle.Fill,
        MinimumSize = new Size(0, 220),
    };
    private readonly FilmstripControl _filmstrip = new();
    private readonly FilmstripFramePipeline _filmstripPipeline;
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
    private readonly Label _thumbnailStatusLabel = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(12, 8, 3, 0), AccessibleName = "Video thumbnail status" };
    private readonly ComboBox _sbsChoiceBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 115, AccessibleName = "Video thumbnail SBS eye" };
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

    private Funscript _script = new();
    private string? _scriptPath;
    private bool IsDirty => _timeline.History.IsDirty;

    private MpvSession? _mpv;
    private PendingMpvSeek? _pendingMpvSeek;
    private long _mpvSeekGeneration;
    private Process? _ownedMpvProcess;
    private string? _ownedMpvPipe;
    private CancellationTokenSource _lifetimeCts = new();
    private readonly SemaphoreSlim _playbackTransitionGate = new(1, 1);
    private bool _isClosing;
    private string? _activePipe;
    private bool _syncingZoom;
    private bool _syncingSpeed;
    private double? _observedPlaybackSpeed;
    private bool _ffmpegAvailable;
    private KeypadPlaybackDirection _keypadPlaybackDirection = KeypadPlaybackDirection.Forward;
    private KeypadSpeedMode _keypadSpeedMode = KeypadSpeedMode.WholeNumber;
    private decimal? _pendingKeyboardSpeed;
    private MpvSession? _pendingKeyboardSpeedSession;
    private bool _keyboardSpeedWriteActive;
    private long _keyboardSpeedGeneration;
    private long _filmstripMediaGeneration;
    private long _filmstripRangeGeneration;
    private bool _filmstripViewportDispatchScheduled;
    private bool _filmstripViewportRequestPending;
    private const int FilmstripRequestIntervalMilliseconds = 75;
    private TimelineWheelFilter? _wheelFilter;
    private PatternInsertionDialog? _patternDialog;

    public MainForm() : this(EditorSettings.Load())
    {
    }

    internal MainForm(EditorSettings settings, Func<bool>? confirmDiscardChanges = null)
    {
        _settings = settings;
        _filmstripPipeline = new FilmstripFramePipeline(_filmstrip);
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
        _sbsChoiceBox.Items.AddRange(["No SBS", "Left", "Right", "Top", "Bottom"]);
        _sbsChoiceBox.SelectedIndex = Array.IndexOf(PresentationModeLabels, ToPresentationLabel(_settings.FilmstripPresentationMode));
        if (_sbsChoiceBox.SelectedIndex < 0) _sbsChoiceBox.SelectedIndex = 0;

        Controls.Add(_timeline);
        Controls.Add(_filmstrip);
        Controls.Add(BuildTimelineFooter());
        Controls.Add(BuildZoomBar());
        Controls.Add(BuildTransportBar());
        Controls.Add(BuildFilesBar());
        Controls.Add(_log);
        Controls.Add(BuildMenu());
        UpdateThumbnailAvailability();

        KeyPreview = true;
        KeyDown += OnFormKeyDown;

        _timeline.SeekRequested += OnSeekRequested;
        _timeline.KeypadKeyRequested += OnKeypadKeyRequested;
        _timeline.PlayPauseRequested += async (_, _) => await TogglePlayPauseAsync();
        _centerPlayheadButton.Click += (_, _) => _timeline.CenterPlayhead();
        _timeline.ScriptChanged += (_, _) => UpdateTitle();
        _timeline.MovementReadoutChanged += UpdateMovementReadout;
        _timeline.ViewChanged += (_, _) =>
        {
            SyncFilmstripViewport();
            RequestFilmstripVisibleRange();
        };
        _filmstrip.FrameSelected += OnFilmstripFrameSelected;
        _sbsChoiceBox.SelectedIndexChanged += (_, _) => OnFilmstripPresentationModeChanged();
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
            if (_mpv is not null)
                ShutdownPlayback(terminateOwnedMpv: false);
            else
                await AttachExistingAsync();
        };
        _playPauseButton.Click += async (_, _) => await TogglePlayPauseAsync();
        _speedInput.ValueChanged += async (_, _) =>
        {
            if (!_syncingSpeed)
            {
                ClearPendingKeyboardSpeed();
                _observedPlaybackSpeed = (double)_speedInput.Value;
                await SetPlaybackSpeedAsync((double)_speedInput.Value);
            }
        };
        _resetSpeedButton.Click += async (_, _) =>
        {
            ClearPendingKeyboardSpeed();
            _observedPlaybackSpeed = 1.0;
            await SetPlaybackSpeedAsync(1.0);
        };
        _back10SButton.Click += async (_, _) => await StepAsync(-10);
        _back1SButton.Click += async (_, _) => await StepAsync(-1);
        _backFrameButton.Click += async (_, _) => await StepFrameAsync(forward: false);
        _forwardFrameButton.Click += async (_, _) => await StepFrameAsync(forward: true);
        _forward1SButton.Click += async (_, _) => await StepAsync(1);
        _forward10SButton.Click += async (_, _) => await StepAsync(10);
        _previousPointButton.Click += (_, _) => _timeline.NavigateToPreviousAction();
        _selectedPointButton.Click += (_, _) => _timeline.NavigateToSelectedAction();
        _nextPointButton.Click += (_, _) => _timeline.NavigateToNextAction();
        _timeline.NavigationAvailabilityChanged += (_, _) => UpdatePointNavigationButtons();
        UpdatePointNavigationButtons();
        UpdateKeypadModeIndicator();
        SyncFilmstripViewport();

        foreach (var button in new[] { _launchButton, _attachButton, _playPauseButton, _resetSpeedButton,
            _back10SButton, _back1SButton, _backFrameButton, _forwardFrameButton, _forward1SButton, _forward10SButton,
            _previousPointButton, _selectedPointButton, _nextPointButton })
            button.Click += (_, _) =>
            {
                if (!_isClosing && _timeline.CanFocus) _timeline.Focus();
            };

        _timeline.LoadScript(_script);
        if (_settings.LastScriptPath.Length > 0 && File.Exists(_settings.LastScriptPath))
            LoadScriptFrom(_settings.LastScriptPath);
        UpdateTitle();

        FormClosing += (_, e) =>
        {
            if (IsDirty && !ConfirmDiscardChanges()) { e.Cancel = true; return; }
            _isClosing = true;
            InvalidateFilmstrip("Thumbnails: off", unavailable: true);
            _settings.LastVideoPath = _videoPathBox.Text;
            _settings.MpvIpcPipe = _pipeBox.Text;
            _settings.SpeedColoringEnabled = _timeline.SpeedColoringEnabled;
            _settings.SpeedScaleMode = _timeline.SpeedScaleMode;
            _settings.ManualSpeedMinimumPpS = _timeline.ManualSpeedColorRange.Minimum;
            _settings.ManualSpeedMaximumPpS = _timeline.ManualSpeedColorRange.Maximum;
            if (_scriptPath is not null) _settings.LastScriptPath = _scriptPath;
            _settings.Save();
            if (_wheelFilter is not null) Application.RemoveMessageFilter(_wheelFilter);
            ShutdownPlayback();
            _filmstripPipeline.Dispose();
        };

        MouseDown += (_, _) => _timeline.Focus();
    }

    private void SyncFilmstripViewport()
    {
        _filmstrip.UpdateViewport(
            _timeline.ViewStartSeconds,
            _timeline.PixelsPerSecond,
            _timeline.DurationSeconds);
    }

    private void OnFilmstripFrameSelected(double exactTimestampSeconds)
    {
        // The timestamp comes from FilmstripFrame metadata, not from the
        // clicked screen coordinate. Keep the marker exact even when detached.
        _timeline.SuspendPlaybackFollow();
        _timeline.SetPlayhead(exactTimestampSeconds);
        _thumbnailStatusLabel.Text = $"  Thumbnail: {exactTimestampSeconds:0.###} s";
        // Reuse the normal session-aware path so paused playback verification,
        // replacement, detach, cancellation, and error handling stay unified.
        SeekTo(exactTimestampSeconds, preserveViewport: true);
    }

    private void RequestFilmstripVisibleRange()
    {
        _filmstripViewportRequestPending = true;
        if (_filmstripViewportDispatchScheduled) return;
        _filmstripViewportDispatchScheduled = true;
        _ = RequestFilmstripVisibleRangeThrottledAsync();
    }

    private async Task RequestFilmstripVisibleRangeThrottledAsync()
    {
        try
        {
            var intervalTicks = FilmstripRequestIntervalMilliseconds * (double)Stopwatch.Frequency / 1000;
            var nextRequestAt = Stopwatch.GetTimestamp() + (long)intervalTicks;
            while (_filmstripViewportRequestPending)
            {
                var delayTicks = nextRequestAt - Stopwatch.GetTimestamp();
                if (delayTicks > 0)
                    await Task.Delay(TimeSpan.FromSeconds((double)delayTicks / Stopwatch.Frequency));

                _filmstripViewportRequestPending = false;
                nextRequestAt = Stopwatch.GetTimestamp() + (long)intervalTicks;
                _ = RequestFilmstripVisibleRangeCoreAsync();
            }
        }
        finally
        {
            _filmstripViewportDispatchScheduled = false;
            if (_filmstripViewportRequestPending) RequestFilmstripVisibleRange();
        }
    }

    private async Task RequestFilmstripVisibleRangeCoreAsync()
    {
        try
        {
            if (!CanRequestFilmstripVisibleRange()) return;

            var source = new FilmstripSourceIdentity(_videoPathBox.Text, _filmstripMediaGeneration);
            var viewportSeconds = Math.Max(1, _filmstrip.Width / Math.Max(0.001, _timeline.PixelsPerSecond));
            var rangeGeneration = ++_filmstripRangeGeneration;
            var sampleIntervalSeconds = FilmstripControl.GetSampleIntervalSeconds(_timeline.PixelsPerSecond);
            var presentationMode = ToPresentationMode(_sbsChoiceBox.SelectedItem?.ToString());
            var visibleRequests = FilmstripFrameRequestPlanner.PlanVisibleRange(
                source,
                _timeline.ViewStartSeconds,
                _timeline.ViewStartSeconds + viewportSeconds,
                sampleIntervalSeconds,
                0,
                _timeline.DurationSeconds,
                presentationMode,
                FilmstripFrameRequestPlanner.MaximumFallbackRequests - 8);
            var prefetchRequests = FilmstripFrameRequestPlanner.PlanVisibleRange(
                source,
                _timeline.ViewStartSeconds,
                _timeline.ViewStartSeconds + viewportSeconds,
                sampleIntervalSeconds,
                1,
                _timeline.DurationSeconds,
                presentationMode,
                8);
            var requests = visibleRequests.Concat(prefetchRequests).Distinct()
                .Take(FilmstripFrameRequestPlanner.MaximumFallbackRequests)
                .Select(request => request with { RangeGeneration = rangeGeneration }).ToArray();

            var outcome = await _filmstripPipeline.RequestVisibleRangeAsync(
                _videoPathBox.Text, _settings.FfmpegPath, requests);
            if (!_isClosing && rangeGeneration == _filmstripRangeGeneration)
            {
                if (outcome.Succeeded)
                    _thumbnailStatusLabel.Text = "  Thumbnails: ready";
                else
                {
                    _thumbnailStatusLabel.Text = "  Thumbnails: extraction failed";
                    Log($"Thumbnail extraction failed: {string.Join(" ", outcome.Failures)}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // A newer viewport superseded this range.
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException)
        {
            if (!_isClosing)
            {
                _thumbnailStatusLabel.Text = "  Thumbnails: extraction failed";
                Log($"Thumbnail extraction failed: {ex.Message}");
            }
        }
    }

    private void OnFilmstripPresentationModeChanged()
    {
        var mode = ToPresentationMode(_sbsChoiceBox.SelectedItem?.ToString());
        if (string.Equals(_settings.FilmstripPresentationMode, mode, StringComparison.Ordinal)) return;
        _settings.FilmstripPresentationMode = mode;
        _settings.Save();
        _filmstripRangeGeneration++;
        _filmstripPipeline.ResetSource();
        if (!CanRequestFilmstripVisibleRange()) return;
        _filmstrip.SetUnavailable(false);
        _thumbnailStatusLabel.Text = "  Thumbnails: loading";
        RequestFilmstripVisibleRange();
    }

    private bool CanRequestFilmstripVisibleRange() =>
        !_isClosing && _settings.VideoThumbnailsEnabled && _ffmpegAvailable
        && !string.IsNullOrWhiteSpace(_videoPathBox.Text) && File.Exists(_videoPathBox.Text);

    private static string NormalizePresentationMode(string? mode) => mode switch
    {
        "Left" or "Right" or "Top" or "Bottom" => mode,
        _ => "NoSbs",
    };

    private static string ToPresentationMode(string? label) => label switch
    {
        "Left" or "Right" or "Top" or "Bottom" => label,
        _ => "NoSbs",
    };

    private static string ToPresentationLabel(string? mode) => NormalizePresentationMode(mode) switch
    {
        "Left" => "Left",
        "Right" => "Right",
        "Top" => "Top",
        "Bottom" => "Bottom",
        _ => "No SBS",
    };

    private Control BuildMenu()
    {
        var menu = new MenuStrip();
        var file = new ToolStripMenuItem("File");
        file.DropDownItems.Add(new ToolStripMenuItem("New Funscript", null, (_, _) => NewScript())
        {
            ShortcutKeys = Keys.Control | Keys.N,
        });
        file.DropDownItems.Add(new ToolStripMenuItem("Open Funscript…", null, (_, _) => OpenScript())
        {
            ShortcutKeys = Keys.Control | Keys.O,
        });
        file.DropDownItems.Add(new ToolStripMenuItem("Save Funscript", null, (_, _) => SaveScript(false))
        {
            ShortcutKeys = Keys.Control | Keys.S,
        });
        file.DropDownItems.Add("Save Funscript As…", null, (_, _) => SaveScript(true));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add("Open Video…", null, (_, _) => OpenVideo());
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add("Exit", null, (_, _) => Close());
        menu.Items.Add(file);

        var edit = new ToolStripMenuItem("Edit");
        var undo = new ToolStripMenuItem("Undo", null, (_, _) => _timeline.Undo()) { ShortcutKeys = Keys.Control | Keys.Z };
        var redo = new ToolStripMenuItem("Redo", null, (_, _) => _timeline.Redo()) { ShortcutKeys = Keys.Control | Keys.Y };
        edit.DropDownOpening += (_, _) =>
        {
            undo.Enabled = _timeline.History.CanUndo;
            redo.Enabled = _timeline.History.CanRedo;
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
        var view = new ToolStripMenuItem("View");
        var thumbnails = new ToolStripMenuItem("Enable video thumbnails")
        {
            CheckOnClick = true,
            Checked = _settings.VideoThumbnailsEnabled,
        };
        thumbnails.CheckedChanged += (_, _) =>
        {
            _settings.VideoThumbnailsEnabled = thumbnails.Checked;
            UpdateThumbnailAvailability();
        };
        view.DropDownItems.Add(thumbnails);
        menu.Items.Add(view);
        return menu;
    }

    private void UpdateThumbnailAvailability()
    {
        _ffmpegAvailable = FfmpegDiscovery.TryResolve(_settings.FfmpegPath, out _);
        InvalidateFilmstrip(
            !_settings.VideoThumbnailsEnabled
                ? "Thumbnails: off"
                : _ffmpegAvailable
                    ? "Thumbnails: ready"
                    : "Thumbnails: unavailable (FFmpeg not found)",
            unavailable: !_settings.VideoThumbnailsEnabled || !_ffmpegAvailable);
    }

    private void InvalidateFilmstrip(string status, bool unavailable)
    {
        _filmstripRangeGeneration++;
        _filmstripPipeline.ResetSource();
        _filmstrip.SetUnavailable(unavailable);
        _filmstrip.ClearFrameStates();
        _thumbnailStatusLabel.Text = $"  {status}";
    }

    private void OpenMovementSpeedPreferences()
    {
        using var dialog = new MovementSpeedPreferencesDialog(
            _timeline.SpeedColoringEnabled,
            _timeline.SpeedScaleMode,
            _timeline.ManualSpeedColorRange,
            _timeline.FittedSpeedColorRange,
            _script.Actions,
            _scriptPath is not null);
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
            () => _script.Actions,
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
        PatternInsertionPlan plan;
        try
        {
            plan = PatternInsertionPlan.Create(_script.Actions, generated);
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
        _timeline.ReplaceActions(candidate.Actions, generated.StartMs);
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
        openScript.Click += (_, _) => OpenScript();
        var newScript = new Button { Text = "New", AutoSize = true };
        newScript.Click += (_, _) => NewScript();
        var saveScript = new Button { Text = "Save", AutoSize = true };
        saveScript.Click += (_, _) => SaveScript(false);
        var saveScriptAs = new Button { Text = "Save As…", AutoSize = true };
        saveScriptAs.Click += (_, _) => SaveScript(true);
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
        speedControls.Controls.Add(new Label { Text = "  SBS:", AutoSize = true, Margin = new Padding(12, 8, 3, 0) });
        speedControls.Controls.Add(_sbsChoiceBox);
        speedControls.Controls.Add(_thumbnailStatusLabel);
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
        if (_mpv is null || !_speedInput.Enabled) return;
        if (!await SetPlaybackDirectionAsync(direction == KeypadPlaybackDirection.Forward)) return;
        _keypadPlaybackDirection = direction;
        UpdateKeypadModeIndicator();
    }

    private async Task ApplyKeypadSpeedAsync(int digit)
    {
        var session = _mpv;
        if (session is null || !_speedInput.Enabled || digit is < 0 or > 9) return;

        if (_keypadSpeedMode == KeypadSpeedMode.WholeNumber
            && (digit < 1 || digit > Math.Floor((double)_speedInput.Maximum)))
            return;

        if (!TryMapKeypadSpeed(digit, _keypadSpeedMode == KeypadSpeedMode.WholeNumber,
                _speedInput.Minimum, _speedInput.Maximum, _speedInput.DecimalPlaces, out var speed))
            return;

        if (!await SetPlaybackDirectionAsync(_keypadPlaybackDirection == KeypadPlaybackDirection.Forward))
        {
            ClearPendingKeyboardSpeed();
            return;
        }

        QueueKeyboardSpeedTarget(speed, session);
        if (_keyboardSpeedWriteActive) return;
        _keyboardSpeedWriteActive = true;
        _ = DrainKeyboardSpeedAsync(session, _keyboardSpeedGeneration);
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
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 6, RowCount = 1, AutoSize = true, Padding = new Padding(6, 0, 6, 0) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label { Text = "Zoom", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 12, 6, 3) }, 0, 0);
        _zoomSlider.Dock = DockStyle.Fill;
        layout.Controls.Add(_zoomSlider, 1, 0);

        _centerPlayheadButton.Margin = new Padding(6, 8, 3, 3);
        layout.Controls.Add(_centerPlayheadButton, 2, 0);
        var halfSecond = new Button
        {
            Text = "0.5 s",
            AutoSize = true,
            Margin = new Padding(6, 8, 3, 3),
            AccessibleDescription = "Show a half-second timeline span centered on the playhead.",
        };
        halfSecond.Click += (_, _) => _timeline.ZoomToSpan(0.5);
        layout.Controls.Add(halfSecond, 3, 0);
        var oneSecond = new Button
        {
            Text = "1 s",
            AutoSize = true,
            Margin = new Padding(6, 8, 3, 3),
            AccessibleDescription = "Show a one-second timeline span centered on the playhead.",
        };
        oneSecond.Click += (_, _) => _timeline.ZoomToSpan(1);
        layout.Controls.Add(oneSecond, 4, 0);
        var fit = new Button { Text = "Fit All", AutoSize = true, Margin = new Padding(6, 8, 3, 3) };
        fit.Click += (_, _) => _timeline.ZoomToFit();
        layout.Controls.Add(fit, 5, 0);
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

    private void UpdateTitle()
    {
        _scriptPathBox.Text = _scriptPath ?? "";
        Text = $"ScriptSyncPilot – Funscript Editor – {(_scriptPath is null ? "untitled" : Path.GetFileName(_scriptPath))}{(IsDirty ? " *" : "")}";
    }

    private bool ConfirmDiscardChanges() => _confirmDiscardChanges();

    private bool ConfirmDiscardChangesFromUser() =>
        MessageBox.Show(this, "Discard unsaved changes?", "ScriptSyncPilot", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;

    private void NewScript()
    {
        if (IsDirty && !ConfirmDiscardChanges()) return;
        _script = new Funscript();
        _scriptPath = null;
        _timeline.LoadScript(_script);
        _patternDialog?.InvalidatePreview();
        UpdateTitle();
    }

    private void OpenScript()
    {
        if (IsDirty && !ConfirmDiscardChanges()) return;
        using var dlg = new OpenFileDialog { Filter = "Funscript|*.funscript;*.json|All files|*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        LoadScriptFrom(dlg.FileName);
    }

    private void LoadScriptFrom(string path)
    {
        try
        {
            _script = Funscript.Load(path);
            _scriptPath = path;
            _timeline.LoadScript(_script);
            _patternDialog?.InvalidatePreview();
            UpdateTitle();
            Log($"Loaded funscript with {_script.Actions.Count} actions from {path}.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "Could not open funscript", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void SaveScript(bool forcePickPath)
    {
        var path = _scriptPath;
        if (forcePickPath || path is null)
        {
            using var dlg = new SaveFileDialog { Filter = "Funscript|*.funscript", FileName = path ?? "script.funscript" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            path = dlg.FileName;
        }

        try
        {
            _script.Save(path);
            _scriptPath = path;
            _timeline.History.MarkSaved();
            UpdateTitle();
            Log($"Saved {_script.Actions.Count} actions to {path}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "Could not save funscript", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OpenVideo()
    {
        using var dlg = new OpenFileDialog { Filter = "Video files|*.mp4;*.mkv;*.webm;*.avi;*.mov|All files|*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        InvalidateFilmstrip("Thumbnails: loading", unavailable: false);
        _videoPathBox.Text = dlg.FileName;
        _filmstripMediaGeneration++;
        // Opening a video is also a valid thumbnail-only workflow.  Previously
        // the first request was only triggered by an mpv duration notification,
        // leaving the filmstrip stuck in Loading when mpv was not attached.
        RequestFilmstripVisibleRange();
    }

    private async Task LaunchMpvAsync()
    {
        if (string.IsNullOrWhiteSpace(_videoPathBox.Text))
        {
            MessageBox.Show(this, "Pick a video first.", "ScriptSyncPilot");
            return;
        }

        _launchButton.Enabled = false;
        _attachButton.Enabled = false;
        var transitionAcquired = false;
        try
        {
            await _playbackTransitionGate.WaitAsync();
            transitionAcquired = true;
            ShutdownPlayback();
            var pipe = $@"\\.\pipe\ssp-funscript-editor-{Environment.ProcessId}";
            try
            {
                _ownedMpvProcess = Process.Start(new ProcessStartInfo
                {
                    FileName = _settings.MpvPath,
                    ArgumentList = { $"--input-ipc-server={pipe}", "--pause", "--speed=1", _videoPathBox.Text },
                    UseShellExecute = false,
                });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
            {
                Log($"Failed to launch mpv ('{_settings.MpvPath}'): {ex.Message}");
                return;
            }

            _pipeBox.Text = pipe;
            _ownedMpvPipe = pipe;
            await AttachAsync(pipe);
        }
        finally
        {
            if (transitionAcquired) _playbackTransitionGate.Release();
            _launchButton.Enabled = !_isClosing;
            _attachButton.Enabled = !_isClosing;
        }
    }

    private async Task AttachExistingAsync()
    {
        _launchButton.Enabled = false;
        _attachButton.Enabled = false;
        var transitionAcquired = false;
        try
        {
            await _playbackTransitionGate.WaitAsync();
            transitionAcquired = true;
            var pipe = _pipeBox.Text;
            var preserveOwnedPlayer = _ownedMpvProcess is { HasExited: false }
                && string.Equals(pipe, _ownedMpvPipe, StringComparison.OrdinalIgnoreCase);
            ShutdownPlayback(terminateOwnedMpv: !preserveOwnedPlayer);
            await AttachAsync(pipe);
        }
        finally
        {
            if (transitionAcquired) _playbackTransitionGate.Release();
            _launchButton.Enabled = !_isClosing;
            _attachButton.Enabled = !_isClosing;
        }
    }

    private async Task AttachAsync(string pipe)
    {
        var lifetimeCts = new CancellationTokenSource();
        _lifetimeCts = lifetimeCts;
        var mpv = new MpvSession();
        mpv.PositionChanged += seconds => OnMpvPositionChanged(mpv, seconds);
        mpv.PauseChanged += paused => OnMpvPauseChanged(mpv, paused);
        mpv.DurationChanged += seconds => OnMpvDurationChanged(mpv, seconds);
        mpv.SpeedChanged += speed => OnMpvSpeedChanged(mpv, speed);
        mpv.FrameRateChanged += frameRate => OnMpvFrameRateChanged(mpv, frameRate);
        mpv.Disconnected += () => OnMpvDisconnected(mpv);

        try
        {
            await mpv.AttachAsync(pipe, lifetimeCts.Token);
            if (_isClosing || lifetimeCts.IsCancellationRequested || !ReferenceEquals(_lifetimeCts, lifetimeCts))
            {
                mpv.Dispose();
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or ArgumentException)
        {
            Log($"Could not attach to '{pipe}': {ex.Message}");
            mpv.Dispose();
            if (ReferenceEquals(_lifetimeCts, lifetimeCts)) ShutdownPlayback();
            return;
        }

        _mpv = mpv;
        _activePipe = pipe;
        _attachButton.Text = "Detach";
        OnMpvPositionChanged(mpv, mpv.PositionSeconds);
        OnMpvPauseChanged(mpv, mpv.IsPaused);
        OnMpvDurationChanged(mpv, mpv.DurationSeconds);
        _timeline.VideoFrameRate = mpv.FrameRate;
        SetPlaybackControlsEnabled(true);
        if (mpv.Speed is { } speed) OnMpvSpeedChanged(mpv, speed);
        _ = RefreshMpvFrameRateAsync(mpv, lifetimeCts.Token);
        Log($"Attached to mpv IPC pipe '{pipe}'.");
    }

    private void SetPlaybackControlsEnabled(bool enabled)
    {
        _playPauseButton.Enabled = enabled;
        _back10SButton.Enabled = enabled;
        _back1SButton.Enabled = enabled;
        _backFrameButton.Enabled = enabled;
        _forwardFrameButton.Enabled = enabled;
        _forward1SButton.Enabled = enabled;
        _forward10SButton.Enabled = enabled;
        if (!enabled)
        {
            ClearPendingKeyboardSpeed();
            _observedPlaybackSpeed = null;
            _speedInput.Enabled = false;
            _resetSpeedButton.Enabled = false;
            _speedLabel.Text = "Player rate: unknown";
            _syncingSpeed = true;
            try { _speedInput.Value = 1.00m; }
            finally { _syncingSpeed = false; }
        }
    }

    private void OnMpvPositionChanged(MpvSession session, double seconds)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            if (!ReferenceEquals(_mpv, session)) return;
            if (!ShouldApplyMpvPositionUpdate(session)) return;
            _timeline.SetPlayhead(seconds, followPlayback: !session.IsPaused);
            _timeLabel.Text = $"{seconds:0.000} / {session.DurationSeconds:0.000} s";
        });
    }

    private bool ShouldApplyMpvPositionUpdate(MpvSession session)
    {
        if (_pendingMpvSeek is not { } pending || !ReferenceEquals(pending.Session, session))
            return true;

        if (!session.IsPaused)
        {
            _pendingMpvSeek = null;
            return true;
        }

        // time-pos notifications carry no seek generation, so even a plausible value
        // may belong to an older paused seek. The correlated get_property response
        // reconciles the current generation instead.
        return false;
    }

    internal static bool IsPositionNearSeekTarget(double targetSeconds, double reportedPositionSeconds) =>
        IsPositionNearSeekTarget(targetSeconds, reportedPositionSeconds, frameRate: null);

    internal static bool IsPositionNearSeekTarget(double targetSeconds, double reportedPositionSeconds, double? frameRate)
    {
        if (!double.IsFinite(targetSeconds) || !double.IsFinite(reportedPositionSeconds)) return false;
        var tolerance = frameRate is > 0 && double.IsFinite(frameRate.Value)
            ? Math.Max(SeekPositionToleranceSeconds, 0.5 / frameRate.Value)
            : SeekPositionToleranceSeconds;
        return Math.Abs(reportedPositionSeconds - targetSeconds) <= tolerance;
    }

    private void OnMpvPauseChanged(MpvSession session, bool paused)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            if (!ReferenceEquals(_mpv, session)) return;
            _playPauseButton.Text = paused ? "Play" : "Pause";
            if (!paused && _pendingMpvSeek is { } pending && ReferenceEquals(pending.Session, session))
                _pendingMpvSeek = null;
        });
    }

    private void OnMpvDurationChanged(MpvSession session, double seconds)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            if (!ReferenceEquals(_mpv, session)) return;
            _timeline.UpdateDuration(seconds);
            RequestFilmstripVisibleRange();
            _timeLabel.Text = $"{session.PositionSeconds:0.000} / {seconds:0.000} s";
        });
    }

    private async Task RefreshMpvFrameRateAsync(MpvSession session, CancellationToken cancellationToken)
    {
        try
        {
            OnMpvFrameRateChanged(session, await session.GetFrameRateAsync(cancellationToken));
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // Frame-rate observations remain active; the initial query is best-effort.
        }
    }

    private void OnMpvFrameRateChanged(MpvSession session, double? frameRate)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            if (!ReferenceEquals(_mpv, session)) return;
            _timeline.VideoFrameRate = frameRate;
        });
    }

    private void OnMpvSpeedChanged(MpvSession session, double speed)
    {
        if (_isClosing || IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(() =>
            {
                ApplySpeedUpdateIfCurrentSession(_mpv, session, _isClosing || IsDisposed, () =>
                {
                    _syncingSpeed = true;
                    try
                    {
                        _observedPlaybackSpeed = speed;
                        _speedInput.Value = decimal.Round((decimal)Math.Clamp(speed,
                            (double)_speedInput.Minimum, (double)_speedInput.Maximum), _speedInput.DecimalPlaces);
                        _speedLabel.Text = $"Player rate: {speed:G}x";
                        _speedInput.Enabled = true;
                        _resetSpeedButton.Enabled = true;
                        if (_pendingKeyboardSpeedSession is not null
                            && ReferenceEquals(_pendingKeyboardSpeedSession, session)
                            && _pendingKeyboardSpeed is { } pending
                            && _speedInput.Value == pending)
                        {
                            _pendingKeyboardSpeed = null;
                            _pendingKeyboardSpeedSession = null;
                        }
                    }
                    finally { _syncingSpeed = false; }
                });
            });
        }
        catch (InvalidOperationException) when (_isClosing || IsDisposed || !IsHandleCreated)
        {
        }
    }

    private void OnMpvDisconnected(MpvSession disconnectedSession)
    {
        if (IsDisposed) return;
        BeginInvoke(() =>
        {
            if (!ReferenceEquals(_mpv, disconnectedSession)) return;

            Log($"mpv disconnected ('{_activePipe}').");
            ShutdownPlayback();
        });
    }

    // Relative seek by whole seconds (positive or negative); single-frame steps go through StepFrameAsync.
    private async Task StepAsync(double deltaSeconds)
    {
        var session = _mpv;
        if (session is null) return;
        var cancellationToken = _lifetimeCts.Token;
        var generation = BeginRelativeSeek();
        try
        {
            await session.SeekRelativeAsync(deltaSeconds, cancellationToken);
            if (session.IsPaused)
                await AlignPausedTransportSeekAsync(session, generation, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            Log($"Seek failed: {ex.Message}");
        }
    }

    private async Task StepFrameAsync(bool forward)
    {
        var session = _mpv;
        if (session is null) return;
        var cancellationToken = _lifetimeCts.Token;
        var generation = BeginRelativeSeek();
        try
        {
            await session.StepFrameAsync(forward, cancellationToken);
            if (session.IsPaused)
                await AlignPausedTransportSeekAsync(session, generation, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            Log($"Frame step failed: {ex.Message}");
        }
    }

    private long BeginRelativeSeek()
    {
        var generation = ++_mpvSeekGeneration;
        _pendingMpvSeek = null;
        return generation;
    }

    private async Task AlignPausedTransportSeekAsync(MpvSession session, long generation, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(PendingSeekVerificationDelayMs, cancellationToken);
            using var queryTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            queryTimeout.CancelAfter(PendingSeekQueryTimeoutMs);
            var actualSeconds = await session.GetPositionAsync(queryTimeout.Token);
            if (cancellationToken.IsCancellationRequested
                || generation != _mpvSeekGeneration
                || !ReferenceEquals(_mpv, session)
                || !session.IsPaused)
                return;

            _timeline.SetPlayheadAtFollowAnchor(actualSeconds);
            _timeLabel.Text = $"{actualSeconds:0.000} / {session.DurationSeconds:0.000} s";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (generation == _mpvSeekGeneration && ReferenceEquals(_mpv, session))
                Log($"Could not update the paused seek position: {ex.Message}");
        }
    }

    private void OnFormKeyDown(object? sender, KeyEventArgs e)
    {
        // Playback stepping belongs to the timeline context. Let text fields,
        // numeric inputs, sliders, and other focused controls handle their own keys.
        if (!_timeline.Focused) return;
        switch (e.KeyCode)
        {
            case Keys.Left when e.Control && _mpv is not null:
                _ = StepAsync(-10);
                break;
            case Keys.Right when e.Control && _mpv is not null:
                _ = StepAsync(10);
                break;
            case Keys.Left when e.Shift && _mpv is not null:
                _ = StepAsync(-1);
                break;
            case Keys.Right when e.Shift && _mpv is not null:
                _ = StepAsync(1);
                break;
            case Keys.Left when _mpv is not null:
                _ = StepFrameAsync(forward: false);
                break;
            case Keys.Right when _mpv is not null:
                _ = StepFrameAsync(forward: true);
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
        if (_mpv is null || !_speedInput.Enabled || direction is not (-1 or 1))
            return Task.CompletedTask;

        var current = _pendingKeyboardSpeed
            ?? (_observedPlaybackSpeed is { } observed
                ? decimal.Round((decimal)observed, _speedInput.DecimalPlaces)
                : _speedInput.Value);
        if ((current > _speedInput.Maximum && direction > 0)
            || (current < _speedInput.Minimum && direction < 0))
            return Task.CompletedTask;
        if (!TryCalculateKeyboardSpeed(current, direction, _speedInput.Increment,
                _speedInput.Minimum, _speedInput.Maximum, _speedInput.DecimalPlaces, out var clamped))
            return Task.CompletedTask;

        var session = _mpv;
        if (session is null) return Task.CompletedTask;
        QueueKeyboardSpeedTarget(clamped, session);
        var generation = _keyboardSpeedGeneration;
        if (_keyboardSpeedWriteActive) return Task.CompletedTask;

        _keyboardSpeedWriteActive = true;
        return DrainKeyboardSpeedAsync(session, generation);
    }

    private void QueueKeyboardSpeedTarget(decimal target, MpvSession? session)
    {
        if (session is null) return;
        _pendingKeyboardSpeed = target;
        _pendingKeyboardSpeedSession = session;
    }

    private async Task<bool> SetPlaybackDirectionAsync(bool forward)
    {
        var session = _mpv;
        if (session is null || _isClosing) return false;
        try
        {
            await session.SetPlayDirectionAsync(forward, _lifetimeCts.Token);
            return true;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or ArgumentException)
        {
            if (!_isClosing && ReferenceEquals(_mpv, session))
                Log($"Playback direction change failed: {ex.Message}");
            return false;
        }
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

    private async Task DrainKeyboardSpeedAsync(MpvSession session, long generation)
    {
        decimal? sent = null;
        while (ReferenceEquals(_mpv, session) && generation == _keyboardSpeedGeneration)
        {
            var target = _pendingKeyboardSpeed;
            if (target is null || !ReferenceEquals(_pendingKeyboardSpeedSession, session)) break;
            if (target == sent) break;

            sent = target;
            if (!await SetPlaybackSpeedAsync((double)target.Value, session))
            {
                if (generation == _keyboardSpeedGeneration) ClearPendingKeyboardSpeed();
                break;
            }

            if (_pendingKeyboardSpeed == sent) break;
        }

        if (generation == _keyboardSpeedGeneration)
            _keyboardSpeedWriteActive = false;
    }

    private void ClearPendingKeyboardSpeed()
    {
        _pendingKeyboardSpeed = null;
        _pendingKeyboardSpeedSession = null;
        _keyboardSpeedGeneration++;
        _keyboardSpeedWriteActive = false;
    }

    private void OnPatternDialogKeyDown(KeyEventArgs e)
    {
        if (e.Control && !e.Alt && !e.Shift)
        {
            switch (e.KeyCode)
            {
                case Keys.N:
                    NewScript();
                    break;
                case Keys.O:
                    OpenScript();
                    break;
                case Keys.S:
                    SaveScript(false);
                    break;
                default:
                    return;
            }

            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
    }

    private async Task TogglePlayPauseAsync()
    {
        if (_mpv is null) return;
        try
        {
            await _mpv.SetPauseAsync(!_mpv.IsPaused, _lifetimeCts.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            Log($"Play/pause failed: {ex.Message}");
        }
    }

    private async Task<bool> SetPlaybackSpeedAsync(double speed, MpvSession? expectedSession = null)
    {
        var session = _mpv;
        if (session is null || _isClosing || (expectedSession is not null && !ReferenceEquals(session, expectedSession))) return false;
        var token = _lifetimeCts.Token;
        return await SendPlaybackSpeedAsync(
            session,
            (capturedSession, cancellationToken) => capturedSession.SetSpeedAsync(speed, cancellationToken),
            token,
            capturedSession => !_isClosing && ReferenceEquals(_mpv, capturedSession),
            Log);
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
        => SeekTo(seconds, preserveViewport: false);

    private void SeekTo(double seconds, bool preserveViewport)
    {
        var session = _mpv;
        if (session is null) return;
        var generation = ++_mpvSeekGeneration;
        var pending = session.IsPaused
            ? new PendingMpvSeek(session, seconds, generation, preserveViewport)
            : null;
        _pendingMpvSeek = pending;
        _ = SeekAsync(session, seconds, pending, preserveViewport);
    }

    private void MovePlayheadTo(double seconds)
    {
        _timeline.SetPlayheadAtFollowAnchor(seconds);
        OnSeekRequested(seconds);
    }

    private async Task SeekAsync(
        MpvSession session,
        double seconds,
        PendingMpvSeek? pendingSeek,
        bool preserveViewport)
    {
        try
        {
            await session.SeekAsync(seconds, _lifetimeCts.Token);
            if (pendingSeek is not null)
                _ = VerifyPendingPausedSeekAsync(pendingSeek);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            Log($"Seek failed: {ex.Message}");
            if (pendingSeek is not null && IsCurrentPendingSeek(pendingSeek))
            {
                _pendingMpvSeek = null;
                UpdatePlayheadAfterSeek(session.PositionSeconds, preserveViewport);
            }
        }
    }

    private void UpdatePlayheadAfterSeek(double seconds, bool preserveViewport)
    {
        if (preserveViewport)
            _timeline.SetPlayhead(seconds);
        else
            _timeline.SetPlayheadAtFollowAnchor(seconds);
    }

    private async Task VerifyPendingPausedSeekAsync(PendingMpvSeek pendingSeek)
    {
        try
        {
            await Task.Delay(PendingSeekVerificationDelayMs, _lifetimeCts.Token);
            var deadline = Environment.TickCount64 + PendingSeekVerificationTimeoutMs;
            var retriedSeek = false;
            double? lastActualSeconds = null;

            while (IsCurrentPendingSeek(pendingSeek) && pendingSeek.Session.IsPaused)
            {
                try
                {
                    using var queryTimeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
                    queryTimeout.CancelAfter(PendingSeekQueryTimeoutMs);
                    var actualSeconds = await pendingSeek.Session.GetPositionAsync(queryTimeout.Token);
                    if (!IsCurrentPendingSeek(pendingSeek) || !pendingSeek.Session.IsPaused) return;
                    lastActualSeconds = actualSeconds;

                    if (IsPositionNearSeekTarget(pendingSeek.TargetSeconds, actualSeconds, pendingSeek.Session.FrameRate))
                    {
                        _pendingMpvSeek = null;
                        UpdatePlayheadAfterSeek(actualSeconds, pendingSeek.PreserveViewport);
                        _timeLabel.Text = $"{actualSeconds:0.000} / {pendingSeek.Session.DurationSeconds:0.000} s";
                        return;
                    }
                }
                catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested)
                {
                    return;
                }
                catch (OperationCanceledException)
                {
                    // Retry below while this seek generation remains current.
                }

                if (!IsCurrentPendingSeek(pendingSeek) || !pendingSeek.Session.IsPaused) return;
                if (!retriedSeek)
                {
                    await pendingSeek.Session.SeekAsync(pendingSeek.TargetSeconds, _lifetimeCts.Token);
                    retriedSeek = true;
                }

                if (Environment.TickCount64 >= deadline)
                {
                    if (!IsCurrentPendingSeek(pendingSeek)) return;
                    KeepRequestedPausedSeek(pendingSeek, lastActualSeconds);
                    _pendingMpvSeek = null;
                    return;
                }

                await Task.Delay(PendingSeekRetryDelayMs, _lifetimeCts.Token);
            }
        }
        catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (IsCurrentPendingSeek(pendingSeek))
            {
                Log($"Could not verify the paused mpv seek: {ex.Message}");
                _pendingMpvSeek = null;
            }
        }
    }

    private bool IsCurrentPendingSeek(PendingMpvSeek pendingSeek) =>
        ReferenceEquals(_pendingMpvSeek, pendingSeek)
        && pendingSeek.Generation == _mpvSeekGeneration
        && ReferenceEquals(_mpv, pendingSeek.Session);

    private void KeepRequestedPausedSeek(PendingMpvSeek pendingSeek, double? lastActualSeconds)
    {
        if (!IsCurrentPendingSeek(pendingSeek)) return;
        if (lastActualSeconds is { } actualSeconds)
            Log($"mpv did not confirm the requested point at {pendingSeek.TargetSeconds:0.000} s (last reported {actualSeconds:0.000} s); resuming position updates.");
        else
            Log("Could not verify the paused mpv seek; resuming position updates.");
    }

    private void ShutdownPlayback(bool terminateOwnedMpv = true)
    {
        InvalidateFilmstrip("Thumbnails: waiting for media", unavailable: false);
        _lifetimeCts.Cancel();
        _mpv?.Dispose();
        _mpv = null;
        _pendingMpvSeek = null;
        _mpvSeekGeneration++;
        _activePipe = null;
        _attachButton.Text = "Attach";
        _timeline.UpdateDuration(0);
        _timeline.VideoFrameRate = null;
        SetPlaybackControlsEnabled(false);

        if (terminateOwnedMpv && _ownedMpvProcess is { HasExited: false })
        {
            try { _ownedMpvProcess.Kill(); }
            catch (InvalidOperationException) { }
        }
        if (terminateOwnedMpv)
        {
            _ownedMpvProcess = null;
            _ownedMpvPipe = null;
        }
    }

    private sealed record PendingMpvSeek(
        MpvSession Session,
        double TargetSeconds,
        long Generation,
        bool PreserveViewport);
}
