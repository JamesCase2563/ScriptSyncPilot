using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.HandySync;
using HandyForm = ScriptSyncPilot.HandySync.MainForm;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class MinimalFormTests
{
    [STATestMethod]
    public void CompactTooltipsShowLiveValuesStatesAndActionAvailability()
    {
        using var main = CreateMain();
        main.Show();
        main.EnterMinimalMode();
        var minimal = main.MinimalView!;
        var toolTip = (ToolTip)typeof(MinimalForm).GetField("_toolTip", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(minimal)!;
        var controls = Descendants(minimal).ToArray();
        var offset = controls.OfType<DeviceSliderControl>().Single(slider => !slider.IsRange);
        var stroke = controls.OfType<DeviceSliderControl>().Single(slider => slider.IsRange);
        main.SessionController.State.Publish(new HandySyncSessionViewState(true, true, true, false, "Playing")
        {
            OffsetMilliseconds = -140, StrokeMinimumPercent = 20, StrokeMaximumPercent = 80,
            CanEditOffset = true, CanEditStroke = true,
            CanToggleAttachment = true, CanToggleConnection = true, CanTogglePlayback = true
        });
        StringAssert.Contains(toolTip.GetToolTip(offset), "-140 ms");
        StringAssert.Contains(toolTip.GetToolTip(stroke), "20–80%");
        var buttons = controls.OfType<StateCircleButton>().ToArray();
        StringAssert.Contains(toolTip.GetToolTip(buttons.Single(button => button.Text == "Attached")), "Click to detach.");
        StringAssert.Contains(toolTip.GetToolTip(buttons.Single(button => button.Text == "Connected")), "Click to disconnect.");
        StringAssert.Contains(toolTip.GetToolTip(buttons.Single(button => button.Text == "Playing")), "Space to pause.");
        Assert.IsTrue(controls.All(control => !string.IsNullOrEmpty(toolTip.GetToolTip(control))));

        main.SessionController.State.Publish(new HandySyncSessionViewState(false, false, false, false, "Idle")
        {
            OffsetMilliseconds = 90, StrokeMinimumPercent = 35, StrokeMaximumPercent = 65
        });
        StringAssert.Contains(toolTip.GetToolTip(offset), "90 ms");
        StringAssert.Contains(toolTip.GetToolTip(stroke), "35–65%");
        StringAssert.Contains(toolTip.GetToolTip(offset), "Adjustment unavailable.");
        foreach (var button in buttons)
        {
            StringAssert.Contains(toolTip.GetToolTip(button), button.Text);
            StringAssert.Contains(toolTip.GetToolTip(button), "Action unavailable.");
            StringAssert.Contains(toolTip.GetToolTip(button.Parent!), button.Text);
        }
        main.SessionController.State.Publish(new HandySyncSessionViewState(false, false, false, true, "Closing"));
        Assert.IsTrue(buttons.All(button => toolTip.GetToolTip(button)?.Contains("Application is closing.") == true));
    }

    [STATestMethod]
    public void CompactPositionSurvivesModeSwitchesAndSettingsReload()
    {
        string? saved = null;
        var settings = new AppSettings();
        Point location;
        using (var main = new HandyForm(settings, _ => throw new InvalidOperationException(),
            value => saved = value.Serialize(), _ => { }))
        {
            main.Show();
            main.EnterMinimalMode();
            var minimal = main.MinimalView!;
            var area = Screen.FromControl(minimal).WorkingArea;
            location = new Point(area.Left + 40, area.Top + 60);
            minimal.Location = location;
            minimal.Close();
            main.Location = new Point(main.Left + 20, main.Top + 20);
            main.EnterMinimalMode();
            Assert.AreEqual(location, minimal.Location);
            main.Close();
            PumpUntil(() => main.IsDisposed);
        }
        Assert.IsNotNull(saved);
        using var restored = new HandyForm(AppSettings.Deserialize(saved),
            _ => throw new InvalidOperationException(), _ => { }, _ => { });
        restored.Show();
        restored.EnterMinimalMode();
        Assert.AreEqual(location, restored.MinimalView!.Location);
    }

    [STATestMethod]
    public void SavedCompactPositionIsClampedToAnAvailableMonitor()
    {
        using var main = new HandyForm(new AppSettings { MinimalWindowX = int.MaxValue, MinimalWindowY = int.MaxValue },
            _ => throw new InvalidOperationException(), _ => { }, _ => { });
        main.Show();
        main.EnterMinimalMode();
        var minimal = main.MinimalView!;
        Assert.IsTrue(Screen.FromControl(minimal).WorkingArea.Contains(minimal.Bounds));
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SpaceOnRangeSliderSwitchesThumbsInsteadOfHandlingPlayback(bool minimalMode)
    {
        using var main = CreateMain();
        main.Show();
        main.SessionController.SetControlAvailability(true, true);
        main.SessionController.SetStrokeRange(20, 80);
        if (minimalMode) main.EnterMinimalMode();
        Form view = minimalMode ? main.MinimalView! : main;
        var stroke = Descendants(view).OfType<DeviceSliderControl>().Single(slider => slider.IsRange);
        Assert.IsTrue(stroke.Focus());
        var keyDown = Message.Create(stroke.Handle, 0x0100, (nint)Keys.Space, 0);
        var character = Message.Create(stroke.Handle, 0x0102, (nint)Keys.Space, 0);
        Assert.IsFalse(HandyPlaybackShortcuts.TryHandle(view, main.SessionController, ref keyDown, Keys.Space));
        Assert.IsFalse(HandyPlaybackShortcuts.TryHandle(view, main.SessionController, ref character, Keys.Space));

        typeof(Control).GetMethod("ProcessKeyMessage", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(stroke, [keyDown]);
        var up = Message.Create(stroke.Handle, 0x0100, (nint)Keys.Up, 0);
        typeof(Control).GetMethod("ProcessKeyMessage", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(stroke, [up]);
        Assert.AreEqual(20, stroke.LowerValue);
        Assert.AreEqual(81, stroke.UpperValue, "Space must select the upper thumb before the arrow adjustment.");
        Assert.AreEqual(81, main.SessionController.State.Current.StrokeMaximumPercent);
    }

    [STATestMethod]
    public void PlaybackShortcutsLeaveTextAndSliderNavigationAlone()
    {
        using var main = CreateMain();
        main.Show();
        var text = Descendants(main).OfType<TextBox>().First(box => !box.ReadOnly);
        text.Focus();
        var message = Message.Create(text.Handle, 0x0100, (nint)Keys.Space, 0);
        Assert.IsFalse(HandyPlaybackShortcuts.TryHandle(main, main.SessionController, ref message, Keys.Space));
        var slider = Descendants(main).OfType<DeviceSliderControl>().First();
        slider.Focus();
        message = Message.Create(slider.Handle, 0x0100, (nint)Keys.Right, 0);
        Assert.IsFalse(HandyPlaybackShortcuts.TryHandle(main, main.SessionController, ref message, Keys.Right));
        Assert.IsFalse(HandyPlaybackShortcuts.TryHandle(main, main.SessionController, ref message, Keys.Control | Keys.Right));
    }

    [STATestMethod]
    [DataRow(FormWindowState.Maximized)]
    [DataRow(FormWindowState.Minimized)]
    public void NonNormalModeRoundTripsPreserveNormalRestoreBounds(FormWindowState windowState)
    {
        using var main = CreateMain();
        main.Show();
        var area = Screen.FromControl(main).WorkingArea;
        main.Bounds = new Rectangle(area.Left + 40, area.Top + 50, 640, 480);
        var normalBounds = main.Bounds;
        for (var iteration = 0; iteration < 3; iteration++)
        {
            main.WindowState = windowState;
            Application.DoEvents();
            Assert.AreEqual(normalBounds, main.RestoreBounds);
            Assert.IsTrue(main.EnterMinimalMode());
            Assert.IsTrue(main.ExitMinimalMode());
            Assert.AreEqual(windowState, main.WindowState);
            Assert.AreEqual(normalBounds, main.RestoreBounds,
                "A mode round trip must preserve the normal geometry behind the non-normal window state.");
            main.WindowState = FormWindowState.Normal;
            Application.DoEvents();
            Assert.AreEqual(normalBounds, main.Bounds);
        }
    }

    [STATestMethod]
    public void KeyboardModeSwitchesRestoreWindowStateAndStopHiddenHoverTimer()
    {
        using var main = CreateMain();
        main.Show();
        main.TopMost = true;
        main.WindowState = FormWindowState.Maximized;
        object?[] arguments = [new Message(), Keys.Control | Keys.Shift | Keys.M];
        var handled = typeof(HandyForm).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(main, arguments);
        Assert.AreEqual(true, handled);
        Assert.IsTrue(main.IsMinimalMode);
        var minimal = main.MinimalView!;
        var timer = (System.Windows.Forms.Timer)typeof(MinimalForm)
            .GetField("_hoverTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(minimal)!;
        Assert.IsTrue(timer.Enabled);
        typeof(MinimalForm).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(minimal, [new KeyEventArgs(Keys.Escape)]);
        Assert.IsFalse(main.IsMinimalMode);
        Assert.IsTrue(main.TopMost);
        Assert.AreEqual(FormWindowState.Maximized, main.WindowState);
        Assert.IsFalse(timer.Enabled);
        main.EnterMinimalMode();
        Assert.AreSame(timer, typeof(MinimalForm)
            .GetField("_hoverTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(minimal));
        typeof(MinimalForm).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(minimal, [new KeyEventArgs(Keys.Control | Keys.Shift | Keys.M)]);
        Assert.IsFalse(main.IsMinimalMode);
        Assert.IsFalse(timer.Enabled);
    }

    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void CompactConnectionAndSlidersUseOneDeviceAcrossModeSwitchesAndShutdown(bool disconnectBeforeClosing)
    {
        using var handler = new CompactDeviceHandler();
        using var hosting = new CompactDeviceHandler();
        var creations = 0;
        var saves = 0;
        using var main = new HandyForm(new AppSettings { ConnectionKey = "synthetic-key" }, key =>
        {
            creations++;
            return new HandyApiClient(key, handler, new Uri("https://example.invalid/api/"), hosting);
        }, _ => saves++, _ => { });
        var script = new ScriptSyncPilot.Common.Funscript();
        main.SessionController.SelectScript(script, "");
        main.Show();
        var controller = main.SessionController;
        var pollTimer = controller.DevicePollTimer;
        var syncTimer = controller.SyncTimer;
        main.EnterMinimalMode();
        var minimal = main.MinimalView!;
        var connection = Descendants(minimal).OfType<StateCircleButton>().Single(button => button.Text == "Disconnected");
        connection.PerformClick();
        PumpUntil(() => connection.Text == "Connected" && connection.Enabled,
            () => string.Join(Environment.NewLine, Descendants(main).OfType<TextBox>().Where(box => box.Multiline).Select(box => box.Text)));
        var client = controller.Handy;
        Assert.IsNotNull(client);
        Assert.IsTrue(pollTimer.Enabled);
        var sliders = Descendants(minimal).OfType<DeviceSliderControl>().ToArray();
        var offset = sliders.Single(slider => !slider.IsRange);
        var stroke = sliders.Single(slider => slider.IsRange);
        Assert.AreEqual(140, offset.LowerValue);
        Assert.AreEqual(20, stroke.LowerValue);
        Assert.AreEqual(80, stroke.UpperValue);
        Assert.IsTrue(offset.Enabled && stroke.Enabled);
        typeof(DeviceSliderControl).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(offset, [new KeyEventArgs(Keys.Right)]);
        typeof(DeviceSliderControl).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(stroke, [new KeyEventArgs(Keys.Up)]);
        PumpUntil(() => handler.OffsetWrites == 1 && handler.StrokeWrites == 1 && !controller.StrokeWriteInFlight);
        Assert.AreEqual(150, handler.Offset);
        Assert.AreEqual(0.21, handler.Minimum, 0.0001);
        for (var iteration = 0; iteration < 3; iteration++)
        {
            minimal.Close();
            Assert.IsFalse(main.IsMinimalMode);
            Assert.AreSame(client, controller.Handy);
            Assert.AreEqual(150, Descendants(main).OfType<DeviceSliderControl>().Single(slider => !slider.IsRange).LowerValue);
            Assert.AreEqual(21, Descendants(main).OfType<DeviceSliderControl>().Single(slider => slider.IsRange).LowerValue);
            main.EnterMinimalMode();
            Assert.AreSame(minimal, main.MinimalView);
            Assert.AreSame(pollTimer, controller.DevicePollTimer);
            Assert.AreSame(syncTimer, controller.SyncTimer);
            Assert.AreSame(script, main.SessionController.SelectedScript);
            Assert.AreEqual("Connected", connection.Text);
        }
        Assert.AreEqual(1, creations);
        Assert.AreEqual(1, handler.OffsetWrites);
        Assert.AreEqual(1, handler.StrokeWrites);
        if (disconnectBeforeClosing)
        {
            connection.PerformClick();
            PumpUntil(() => connection.Text == "Disconnected" && connection.Enabled);
            Assert.IsNull(controller.Handy);
            Assert.AreEqual(1, handler.Stops);
            Assert.AreEqual(1, handler.Disposals);
            Assert.IsFalse(pollTimer.Enabled);
        }
        main.Close();
        PumpUntil(() => main.IsDisposed && controller.DisposalCompleted.IsCompleted);
        Assert.IsTrue(minimal.IsDisposed);
        main.Dispose();
        controller.Dispose();
        Assert.AreEqual(1, saves);
        Assert.AreEqual(1, handler.Stops);
        Assert.AreEqual(1, handler.Disposals);
    }

    [STATestMethod]
    public void CompactControlsFitInsideTheirParentsAndContainOnlyStatusButtons()
    {
        using var main = CreateMain();
        main.Show();
        main.EnterMinimalMode();
        var minimal = main.MinimalView!;
        var controls = Descendants(minimal).ToArray();
        foreach (var control in controls)
        {
            Assert.IsTrue(control.Parent!.ClientRectangle.Contains(control.Bounds),
                $"{control.GetType().Name} ({control.Text}) extends outside its parent: {control.Bounds}.");
        }

        Assert.AreEqual(3, controls.OfType<Button>().Count());
        Assert.IsTrue(controls.OfType<Button>().All(button => button is StateCircleButton));
    }

    [STATestMethod]
    public void RepeatedModeSwitchesReuseViewAndPreserveNormalWindow()
    {
        using var main = CreateMain();
        main.Show();
        var originalBounds = main.Bounds;
        var controller = main.SessionController;
        var minimalButton = Descendants(main).OfType<Button>().Single(button => button.Text == "Minimal mode");
        Assert.IsNull(main.MainMenuStrip);
        for (var iteration = 0; iteration < 3; iteration++)
        {
            minimalButton.PerformClick();
            Assert.IsTrue(main.IsMinimalMode);
            Assert.IsFalse(main.EnterMinimalMode());
            var minimal = main.MinimalView!;
            Assert.AreSame(main, minimal.Owner);
            Assert.IsTrue(minimal.TopMost);
            Assert.IsFalse(main.TopMost);
            Assert.IsFalse(main.Visible);
            Assert.IsTrue(minimal.Visible);
            Assert.IsTrue(main.ExitMinimalMode());
            Assert.IsFalse(main.ExitMinimalMode());
            Assert.IsTrue(main.Visible);
            Assert.IsFalse(minimal.Visible);
            Assert.IsFalse(minimal.TopMost);
            Assert.AreEqual(originalBounds, main.Bounds);
            Assert.AreSame(controller, main.SessionController);
            Assert.AreSame(minimal, main.MinimalView);
        }
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PolledValuesRenderInBothFormsWithoutSchedulingWrites(bool minimalActive)
    {
        using var handler = new CompactDeviceHandler();
        using var client = new HandyApiClient("synthetic-key", handler, new Uri("https://example.invalid/api/"));
        using var main = new HandyForm(new AppSettings { DeviceOffsetMs = -500 }, _ => client, _ => { });
        main.Show();
        main.EnterMinimalMode();
        if (!minimalActive) main.ExitMinimalMode();
        var controller = main.SessionController;
        controller.ReplaceHandyClient(client);
        controller.DeviceControlsSupported = true;
        var poll = controller.PollDeviceValuesAsync();
        PumpUntil(() => poll.IsCompleted);
        poll.GetAwaiter().GetResult();
        foreach (var surface in new Form[] { main, main.MinimalView! })
        {
            var sliders = Descendants(surface).OfType<DeviceSliderControl>().ToArray();
            Assert.AreEqual(140, sliders.Single(slider => !slider.IsRange).LowerValue);
            var stroke = sliders.Single(slider => slider.IsRange);
            Assert.AreEqual(20, stroke.LowerValue);
            Assert.AreEqual(80, stroke.UpperValue);
        }
        Assert.AreEqual(HandySyncValueHealth.Applied, controller.State.Current.OffsetHealth);
        Assert.AreEqual(HandySyncValueHealth.Applied, controller.State.Current.StrokeHealth);
        Assert.AreEqual(0, controller.OffsetEditVersion);
        Assert.AreEqual(0, controller.StrokeEditVersion);
        Assert.IsNull(controller.OffsetWriteCts);
        Assert.IsNull(controller.StrokeWriteCts);
        Assert.AreEqual(0, handler.OffsetWrites);
        Assert.AreEqual(0, handler.StrokeWrites);
    }

    [STATestMethod]
    public void CompactSlidersShareValuesWithMainViewAndKeepTheirOrientation()
    {
        using var main = CreateMain();
        main.Show();
        var controller = main.SessionController;
        main.SessionController.SetControlAvailability(true, true);
        controller.SetOffset(140);
        controller.SetStrokeRange(20, 80);
        main.EnterMinimalMode();
        var sliders = Descendants(main.MinimalView!).OfType<DeviceSliderControl>().ToArray();
        var offset = sliders.Single(slider => !slider.IsRange);
        var stroke = sliders.Single(slider => slider.IsRange);
        Assert.AreEqual(Orientation.Horizontal, offset.Orientation);
        Assert.AreEqual(Orientation.Vertical, stroke.Orientation);
        Assert.AreEqual(140, offset.LowerValue);
        Assert.AreEqual(20, stroke.LowerValue);
        Assert.AreEqual(80, stroke.UpperValue);

        typeof(DeviceSliderControl).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(offset, [new KeyEventArgs(Keys.Right)]);
        Assert.AreEqual(150, controller.State.Current.OffsetMilliseconds);
        var normalOffset = Descendants(main).OfType<DeviceSliderControl>().Single(slider => !slider.IsRange);
        Assert.AreEqual(150, normalOffset.LowerValue);
        Assert.AreEqual(2, controller.OffsetEditVersion);

        controller.SetStrokeRange(35, 65);
        Assert.AreEqual(35, stroke.LowerValue);
        Assert.AreEqual(65, stroke.UpperValue);
        controller.AcceptOffset(90);
        Assert.AreEqual(90, offset.LowerValue);
    }

    [STATestMethod]
    public void IndicatorsTrackPublishedStatesAndCompactViewContainsOnlyEssentialControls()
    {
        using var main = CreateMain();
        main.Show();
        main.EnterMinimalMode();
        var minimal = main.MinimalView!;
        var controls = Descendants(minimal).ToArray();
        Assert.AreEqual(2, controls.OfType<DeviceSliderControl>().Count());
        Assert.IsFalse(controls.Any(control => control is TextBox or Label or ScriptWaveformControl));
        main.SessionController.State.Publish(new HandySyncSessionViewState(true, true, true, false, "Playing")
        {
            CanTogglePlayback = true, CanToggleAttachment = true, CanToggleConnection = true
        });
        var indicators = controls.OfType<StateCircleButton>().ToArray();
        CollectionAssert.AreEquivalent(new[] { "Attached", "Connected", "Playing" }, indicators.Select(button => button.Text).ToArray());
        Assert.IsTrue(indicators.All(button => button.AccessibleName == button.Text && button.Enabled));

        main.SessionController.State.Publish(new HandySyncSessionViewState(false, false, false, false, "Idle"));
        CollectionAssert.AreEquivalent(new[] { "Detached", "Disconnected", "Paused" }, indicators.Select(button => button.Text).ToArray());
        Assert.IsTrue(indicators.All(button => !button.Enabled));
        minimal.Close();
        Assert.IsFalse(main.IsMinimalMode);
        Assert.IsTrue(main.Visible);
    }

    [STATestMethod]
    public void ClosingMinimalViewReturnsToMainAndPreservesSession()
    {
        var saves = 0;
        using var main = CreateMain(() => saves++);
        main.Show();
        var originalBounds = main.Bounds;
        var controller = main.SessionController;
        controller.SetOffset(140);
        main.EnterMinimalMode();
        var minimal = main.MinimalView!;

        minimal.Close();

        Assert.IsFalse(main.IsDisposed);
        Assert.IsFalse(minimal.IsDisposed);
        Assert.IsFalse(main.IsMinimalMode);
        Assert.IsTrue(main.Visible);
        Assert.IsFalse(minimal.Visible);
        Assert.IsFalse(minimal.TopMost);
        Assert.AreEqual(originalBounds, main.Bounds);
        Assert.AreSame(controller, main.SessionController);
        Assert.IsFalse(controller.IsClosing);
        Assert.AreEqual(140, controller.State.Current.OffsetMilliseconds);
        Assert.AreEqual(0, saves);
        Assert.IsTrue(main.EnterMinimalMode());
        Assert.AreSame(minimal, main.MinimalView);
        Assert.IsTrue(minimal.Visible);
    }

    [STATestMethod]
    public void ClosingMainWhileMinimalUsesSharedShutdownAndSavesOnce()
    {
        var saves = 0;
        using var main = CreateMain(() => saves++);
        main.Show();
        main.EnterMinimalMode();
        var minimal = main.MinimalView!;
        main.Close();
        PumpUntil(() => main.IsDisposed);
        Assert.AreEqual(1, saves);
        Assert.IsTrue(minimal.IsDisposed);
    }

    [STATestMethod]
    public void FailedSettingsSaveKeepsMinimalModeUsableForRetry()
    {
        var attempts = 0;
        using var main = CreateMain(() =>
        {
            if (++attempts == 1) throw new SettingsException("test save failure");
        });
        main.Show();
        main.EnterMinimalMode();
        var minimal = main.MinimalView!;
        main.Close();
        Assert.IsFalse(main.IsDisposed);
        Assert.IsTrue(main.IsMinimalMode);
        Assert.IsTrue(minimal.Visible);
        Assert.IsFalse(main.SessionController.IsClosing);
        main.Close();
        PumpUntil(() => main.IsDisposed);
        Assert.AreEqual(2, attempts);
    }

    [STATestMethod]
    public void CompactPlaybackActionsUseOneSharedMpvSession()
    {
        var pipeName = "ssp-minimal-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var observations = 0;
        var pauseCommands = 0;
        var seeks = new System.Collections.Concurrent.ConcurrentQueue<double>();
        var player = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync(stop.Token);
            using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            try
            {
                while (await reader.ReadLineAsync(stop.Token) is { } line)
                {
                    using var message = JsonDocument.Parse(line);
                    var command = message.RootElement.GetProperty("command");
                    if (command[0].GetString() == "observe_property") Interlocked.Increment(ref observations);
                    if (command[0].GetString() == "seek")
                    {
                        Assert.AreEqual("relative+exact", command[2].GetString());
                        seeks.Enqueue(command[1].GetDouble());
                    }
                    if (command[0].GetString() == "set_property" && command[1].GetString() == "pause")
                    {
                        Interlocked.Increment(ref pauseCommands);
                        await writer.WriteLineAsync(JsonSerializer.Serialize(new
                        {
                            @event = "property-change", name = "pause", data = command[2].GetBoolean()
                        }));
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (IOException) { }
        });
        using var main = new HandyForm(new AppSettings { MpvIpcPipe = pipeName },
            _ => throw new InvalidOperationException("Unexpected Handy connection"), _ => { }, _ => { });
        main.SessionController.SelectScript(new ScriptSyncPilot.Common.Funscript(), "");
        main.Show();
        main.EnterMinimalMode();
        var buttons = Descendants(main.MinimalView!).OfType<StateCircleButton>().ToArray();
        buttons.Single(button => button.Text == "Detached").PerformClick();
        PumpUntil(() => main.SessionController.State.Current.IsAttached && buttons.Single(button => button.Text == "Paused").Enabled);
        var session = main.SessionController.Mpv;
        buttons.Single(button => button.Text == "Paused").PerformClick();
        PumpUntil(() => main.SessionController.State.Current.IsPlaying && buttons.Single(button => button.Text == "Playing").Enabled);
        buttons.Single(button => button.Text == "Playing").PerformClick();
        PumpUntil(() => !main.SessionController.State.Current.IsPlaying && buttons.Single(button => button.Text == "Paused").Enabled);
        buttons.Single(button => button.Text == "Attached").Focus();
        SendPlaybackKey(main.MinimalView!, Keys.Space);
        PumpUntil(() => main.SessionController.State.Current.IsPlaying && buttons.Single(button => button.Text == "Playing").Enabled);
        var expectedPauseCommands = Volatile.Read(ref pauseCommands);
        SendPlaybackKey(main.MinimalView!, Keys.Space, repeat: true);
        SendPlaybackKey(main.MinimalView!, Keys.Space, character: true);
        SendPlaybackKey(main.MinimalView!, Keys.Right);
        SendPlaybackKey(main.MinimalView!, Keys.Left);
        SendPlaybackKey(main.MinimalView!, Keys.Up);
        SendPlaybackKey(main.MinimalView!, Keys.Down);
        PumpUntil(() => seeks.Count == 4);
        CollectionAssert.AreEqual(new double[] { 5, -5, 60, -60 }, seeks.ToArray());
        Assert.AreEqual(expectedPauseCommands, Volatile.Read(ref pauseCommands));
        main.ExitMinimalMode();
        Descendants(main).OfType<Button>().Single(button => button.Text == "Detach").Focus();
        SendPlaybackKey(main, Keys.Space);
        PumpUntil(() => !main.SessionController.State.Current.IsPlaying);
        main.EnterMinimalMode();
        Assert.AreSame(session, main.SessionController.Mpv);
        Assert.AreEqual(6, Volatile.Read(ref observations));
        buttons.Single(button => button.Text == "Attached").PerformClick();
        PumpUntil(() => main.SessionController.Mpv is null);
        stop.Cancel();
        PumpUntil(() => player.IsCompleted);
        player.GetAwaiter().GetResult();
    }

    private static HandyForm CreateMain(Action? save = null) =>
        new(new AppSettings(), _ => throw new InvalidOperationException("Unexpected device connection"),
            _ => save?.Invoke(), _ => { });

    private static void SendPlaybackKey(Form form, Keys key, bool repeat = false, bool character = false)
    {
        object?[] args = [Message.Create(form.Handle, character ? 0x0102 : 0x0100,
            (nint)key, repeat ? (nint)(1 << 30) : 0)];
        var handled = form.GetType().GetMethod("ProcessKeyPreview", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, args);
        Assert.AreEqual(true, handled);
    }

    private sealed class CompactDeviceHandler : HttpMessageHandler
    {
        public int Offset { get; private set; } = 140;
        public double Minimum { get; private set; } = 0.2;
        public int OffsetWrites { get; private set; }
        public int StrokeWrites { get; private set; }
        public int Stops { get; private set; }
        public int Disposals { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Put && path == "/api/hstp/offset")
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Offset = body.RootElement.GetProperty("offset").GetInt32();
                OffsetWrites++;
            }
            if (request.Method == HttpMethod.Put && path == "/api/slider/stroke")
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Minimum = body.RootElement.GetProperty("min").GetDouble();
                Assert.AreEqual(0.8, body.RootElement.GetProperty("max").GetDouble(), 0.0001);
                StrokeWrites++;
            }
            if (path == "/api/hssp/stop") Stops++;
            var response = path switch
            {
                "/api/connected" => "{\"result\":{\"connected\":true}}",
                "/api/info" => "{\"result\":{\"fw_status\":0,\"fw_version\":\"4.3.0\"}}",
                "/api/servertime" => JsonSerializer.Serialize(new { server_time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }),
                "/api/capabilities" => "{\"result\":{\"slider\":1}}",
                "/api/settings/slider" => "{\"result\":{}}",
                "/api/hstp/offset" => JsonSerializer.Serialize(new { result = new { offset = Offset } }),
                "/api/slider/stroke" => JsonSerializer.Serialize(new { result = new { min = Minimum, max = 0.8 } }),
                "/api/slider/state" => "{\"result\":{\"motor_temperature\":30}}",
                "/api/hosting/v2/upload" => "{\"url\":\"https://example.invalid/script.csv\"}",
                "/api/mode2" or "/api/hssp/setup" or "/api/hssp/stop" => "{\"result\":{}}",
                _ => throw new InvalidOperationException($"Unexpected compact device request: {request.Method} {path}")
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Disposals++;
            base.Dispose(disposing);
        }
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void PumpUntil(Func<bool> condition, Func<string>? failureMessage = null)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(3))
        {
            Application.DoEvents();
            Thread.Sleep(1);
        }
        Assert.IsTrue(condition(), failureMessage?.Invoke());
    }
}
