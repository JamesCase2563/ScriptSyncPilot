using System.Drawing.Drawing2D;

namespace ScriptSyncPilot.HandySync;

internal sealed class MinimalForm : Form, IHandySyncSessionView
{
    private readonly MainForm _mainForm;
    private readonly HandySyncSessionController _controller;
    private readonly DeviceSliderControl _offset = new()
    {
        AccessibleName = "Device offset (milliseconds)",
        Minimum = -1000, Maximum = 1000, SmallStep = 10, LargeStep = 100,
        Dock = DockStyle.Fill, Margin = Padding.Empty
    };
    private readonly DeviceSliderControl _stroke = new()
    {
        AccessibleName = "Stroke range (percent)",
        Minimum = 0, Maximum = 100, IsRange = true,
        Orientation = Orientation.Vertical, SmallStep = 1, LargeStep = 10,
        MinimumSize = new Size(36, 84), Dock = DockStyle.Fill, Margin = Padding.Empty
    };
    private readonly StateCircleButton _attached = new();
    private readonly StateCircleButton _connected = new();
    private readonly StateCircleButton _playing = new();
    private readonly ToolTip _toolTip = new() { ShowAlways = true };
    private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 100 };
    private HandySyncSessionViewState _state;
    private bool _commandPending;

    public MinimalForm(MainForm mainForm, HandySyncSessionController controller)
    {
        _mainForm = mainForm;
        _controller = controller;
        _state = controller.State.Current;
        Text = "Handy Sync";
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(220, 132);
        Opacity = 0.3;
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        KeyPreview = true;
        _hoverTimer.Tick += (_, _) => UpdateHoverOpacity();
        VisibleChanged += (_, _) =>
        {
            _hoverTimer.Enabled = Visible;
            UpdateHoverOpacity();
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2,
            Padding = new Padding(6)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(_offset, 0, 0);
        layout.SetColumnSpan(_offset, 2);
        layout.Controls.Add(_stroke, 0, 1);
        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1,
            Margin = Padding.Empty
        };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var row = 0; row < 3; row++)
            actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 3));
        actions.Controls.Add(_attached, 0, 0);
        actions.Controls.Add(_connected, 0, 1);
        actions.Controls.Add(_playing, 0, 2);
        layout.Controls.Add(actions, 1, 1);
        Controls.Add(layout);
        Shown += (_, _) => FunscriptFileDrop.Attach(this, mainForm.OpenDroppedScript, () => !controller.IsClosing && !IsDisposed);

        _offset.ValuesChanged += (_, _) => controller.SetOffset(_offset.LowerValue);
        _stroke.ValuesChanged += (_, _) => controller.SetStrokeRange(_stroke.LowerValue, _stroke.UpperValue);
        _attached.Click += async (_, _) => await RunCommandAsync(() =>
            _state.IsAttached ? controller.DetachMpvAsync() : controller.AttachMpvAsync());
        _connected.Click += async (_, _) => await RunCommandAsync(async () =>
        {
            if (_state.IsConnected) await controller.DisconnectHandyAsync();
            else await controller.ConnectHandyAsync();
        });
        _playing.Click += async (_, _) => await RunCommandAsync(() =>
            controller.SetVideoPausedAsync(_state.IsPlaying));
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape || e.KeyData == (Keys.Control | Keys.Shift | Keys.M))
            {
                e.SuppressKeyPress = true;
                mainForm.ExitMinimalMode();
            }
        };
        FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.FormOwnerClosing) return;
            if (controller.AllowClose) return;
            e.Cancel = true;
            if (e.CloseReason == CloseReason.UserClosing)
                mainForm.ExitMinimalMode();
            else
                mainForm.Close();
        };
        controller.AttachView(this);
    }

    bool IHandySyncSessionView.IsAdjustingOffset => _offset.IsBeingAdjusted;
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        HandyPlaybackShortcuts.TryHandle(this, _controller, ref msg, keyData) || base.ProcessCmdKey(ref msg, keyData);

    protected override bool ProcessKeyPreview(ref Message m) =>
        HandyPlaybackShortcuts.TryHandle(this, _controller, ref m, (Keys)(int)m.WParam | ModifierKeys)
        || base.ProcessKeyPreview(ref m);

    bool IHandySyncSessionView.IsAdjustingStroke => _stroke.IsBeingAdjusted;
    void IHandySyncSessionView.OnSessionLogMessage(string message) { }

    void IHandySyncSessionView.OnSessionStateChanged(HandySyncSessionViewState state)
    {
        if (IsDisposed || Disposing) return;
        if (IsHandleCreated && InvokeRequired)
        {
            try { BeginInvoke(() => ((IHandySyncSessionView)this).OnSessionStateChanged(_controller.State.Current)); }
            catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
            return;
        }
        _state = state;
        RenderState();
    }

    private void RenderState()
    {
        if (IsDisposed || Disposing) return;
        if (IsHandleCreated && InvokeRequired)
        {
            try { BeginInvoke(RenderState); }
            catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
            return;
        }
        _offset.SetValues(_state.OffsetMilliseconds, 0);
        _stroke.SetValues(_state.StrokeMinimumPercent, _state.StrokeMaximumPercent);
        _offset.Enabled = _state.CanEditOffset && !_state.IsClosing;
        _stroke.Enabled = _state.CanEditStroke && !_state.IsClosing;
        _attached.SetState(_state.IsAttached, "Attached", "Detached");
        _connected.SetState(_state.IsConnected, "Connected", "Disconnected");
        _playing.SetState(_state.IsPlaying, "Playing", "Paused");
        _attached.Enabled = _state.CanToggleAttachment && !_commandPending && !_state.IsClosing;
        _connected.Enabled = _state.CanToggleConnection && !_commandPending && !_state.IsClosing;
        _playing.Enabled = _state.CanTogglePlayback && !_commandPending && !_state.IsClosing;
        var offset = $"Offset: {_state.OffsetMilliseconds:+#;-#;0} ms. "
            + (_offset.Enabled ? "Drag to adjust; arrow keys change by 10 ms." : "Adjustment unavailable.");
        var stroke = $"Stroke range: {_state.StrokeMinimumPercent}–{_state.StrokeMaximumPercent}%. "
            + (_stroke.Enabled ? "Drag either endpoint; Space switches endpoints; arrow keys change the selected endpoint by 1%." : "Adjustment unavailable.");
        var attached = $"mpv: {_attached.Text}. " + ActionHint(_attached.Enabled, _state.IsAttached ? "Click to detach." : "Click to attach.");
        var connected = $"Handy: {_connected.Text}. " + ActionHint(_connected.Enabled, _state.IsConnected ? "Click to disconnect." : "Click to connect.");
        var playing = $"Playback: {_playing.Text}. " + ActionHint(_playing.Enabled, _state.IsPlaying ? "Click or press Space to pause." : "Click or press Space to play.");
        SetToolTip(_offset, offset);
        SetToolTip(_stroke, stroke);
        SetToolTip(_attached, attached);
        SetToolTip(_connected, connected);
        SetToolTip(_playing, playing);
        var summary = $"{offset}\n{stroke}\n{attached}\n{connected}\n{playing}\nX or Esc: return to full view.";
        SetToolTip(this, summary);
        SetContainerToolTips(this, summary);
    }

    private string ActionHint(bool enabled, string action) => enabled ? action
        : _state.IsClosing ? "Application is closing."
        : _commandPending ? "Command in progress." : "Action unavailable.";

    private void SetToolTip(Control control, string text)
    {
        // Frequent session publications must not restart an unchanged tooltip.
        if (_toolTip.GetToolTip(control) != text) _toolTip.SetToolTip(control, text);
    }

    private void SetContainerToolTips(Control parent, string summary)
    {
        // Disabled controls receive no hover events; their parent exposes the states too.
        foreach (Control child in parent.Controls)
        {
            if (child is not TableLayoutPanel) continue;
            SetToolTip(child, summary);
            SetContainerToolTips(child, summary);
        }
    }

    private async Task RunCommandAsync(Func<Task> command)
    {
        if (_commandPending || _controller.IsClosing) return;
        _commandPending = true;
        RenderState();
        try { await command(); }
        finally
        {
            _commandPending = false;
            if (!IsDisposed) RenderState();
        }
    }

    private void UpdateHoverOpacity()
    {
        var opacity = Visible && Bounds.Contains(Cursor.Position) ? 0.7 : 0.3;
        if (Opacity != opacity) Opacity = opacity;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hoverTimer.Dispose();
            _toolTip.Dispose();
            _controller.DetachView(this);
        }
        base.Dispose(disposing);
    }
}

internal sealed class StateCircleButton : Button
{
    private bool _active;

    public StateCircleButton()
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint, true);
    }

    public void SetState(bool active, string activeText, string inactiveText)
    {
        _active = active;
        Text = active ? activeText : inactiveText;
        AccessibleName = Text;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var diameter = Math.Max(10, (int)(14 * DeviceDpi / 96f));
        using var brush = new SolidBrush(_active ? Color.ForestGreen : Color.Firebrick);
        e.Graphics.FillEllipse(brush, 6, (Height - diameter) / 2, diameter, diameter);
        TextRenderer.DrawText(e.Graphics, Text, Font,
            new Rectangle(diameter + 14, 0, Math.Max(0, Width - diameter - 14), Height),
            Enabled ? ForeColor : SystemColors.GrayText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        if (Focused) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle);
    }
}
