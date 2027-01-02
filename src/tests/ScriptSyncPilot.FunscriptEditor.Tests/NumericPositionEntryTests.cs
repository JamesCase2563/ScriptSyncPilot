using System.Runtime.ExceptionServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class NumericPositionEntryTests
{
    private static long KeyData(int scanCode, bool repeated = false, bool extended = false) =>
        ((long)scanCode << 16) | (repeated ? 1L << 30 : 0) | (extended ? 1L << 24 : 0) | 1;

    private static double ViewportSeconds(TimelineControl timeline) =>
        (timeline.ClientSize.Width - timeline.Padding.Horizontal - 40.0) / timeline.PixelsPerSecond;

    private static double ViewStartSeconds(TimelineControl timeline) =>
        timeline.Controls.OfType<HScrollBar>().Single().Value / 1000.0 - ViewportSeconds(timeline);

    private static int ScrollbarValueForViewStart(TimelineControl timeline, double viewStartSeconds) =>
        (int)Math.Round((viewStartSeconds + ViewportSeconds(timeline)) * 1000);

    private static int TimelineX(TimelineControl timeline, double seconds) =>
        (int)Math.Round(timeline.Padding.Left + (seconds - ViewStartSeconds(timeline)) * timeline.PixelsPerSecond);

    private static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(target)!;

    [TestMethod]
    public void Decoder_MapsAllElevenPhysicalPositionsAndConsumesRepeats()
    {
        var codes = new[] { 0x29, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0a, 0x0b };
        for (var index = 0; index < codes.Length; index++)
        {
            Assert.IsTrue(TimelineControl.TryDecodePositionKey(0x0100, KeyData(codes[index]), true, Keys.None, out var position));
            Assert.AreEqual((int?)(index * 10), position);
            Assert.IsTrue(TimelineControl.TryDecodePositionKey(0x0100, KeyData(codes[index], repeated: true), true, Keys.None, out position));
            Assert.IsNull(position);
        }
    }

    [TestMethod]
    public void Decoder_LeavesModifiersFocusAndOtherMessagesUntouched()
    {
        for (var mask = 1; mask < 8; mask++)
        {
            var modifiers = (mask & 1) != 0 ? Keys.Shift : Keys.None;
            if ((mask & 2) != 0) modifiers |= Keys.Control;
            if ((mask & 4) != 0) modifiers |= Keys.Alt;
            Assert.IsFalse(TimelineControl.TryDecodePositionKey(0x0100, KeyData(0x02), true, modifiers, out var position));
            Assert.IsNull(position);
        }
        Assert.IsFalse(TimelineControl.TryDecodePositionKey(0x0100, KeyData(0x02), false, Keys.None, out _));
        foreach (var message in new[] { 0x0101, 0x0102, 0x0104, 0x0105 })
            Assert.IsFalse(TimelineControl.TryDecodePositionKey(message, KeyData(0x02), true, Keys.None, out _));
        Assert.IsFalse(TimelineControl.TryDecodePositionKey(0x0100, KeyData(0x02, extended: true), true, Keys.None, out _));
    }

    [TestMethod]
    public void Decoder_DoesNotConsumeNavigationRepeatsOrNumpad()
    {
        foreach (var scanCode in new[] { 0x4b, 0x4d, 0x48, 0x50, 0x52, 0x37, 0x10, 0x28, 0x0c })
        {
            foreach (var extended in new[] { false, true })
                Assert.IsFalse(TimelineControl.TryDecodePositionKey(0x0100, KeyData(scanCode, repeated: true, extended: extended), true, Keys.None, out _));
        }
    }

    [TestMethod]
    public void Routing_FocusedTimelineConsumesPhysicalKeyThroughWinFormsPreprocessing()
    {
        RunSta(() =>
        {
            using var form = new Form();
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            var script = new Funscript();
            using var application = new EditorApplication(createDocument: () => script);
            var session = application.CreateSession();
            _ = session.State;
            timeline.BindCommands(session);
            TimelineTestSnapshots.Render(session, timeline);
            form.Show();
            form.Activate();
            Assert.IsTrue(timeline.Focus());
            Assert.IsTrue(timeline.Focused);
            var message = Message.Create(timeline.Handle, 0x0100, (IntPtr)Keys.D1, (IntPtr)KeyData(0x02));
            Assert.AreEqual(PreProcessControlState.MessageProcessed, timeline.PreProcessControlMessage(ref message));
            Assert.AreEqual(1, script.Actions.Count);
            Assert.AreEqual(new FunscriptAction(0, 10), script.Actions[0]);
            var playbackRequests = 0;
            timeline.PlayPauseRequested += (_, _) => playbackRequests++;
            message = Message.Create(timeline.Handle, 0x0100, (IntPtr)Keys.Space, (IntPtr)KeyData(0x39));
            Assert.AreEqual(PreProcessControlState.MessageProcessed, timeline.PreProcessControlMessage(ref message));
            Assert.AreEqual(1, playbackRequests);
            message = Message.Create(timeline.Handle, 0x0100, (IntPtr)Keys.Space, (IntPtr)KeyData(0x39, repeated: true));
            Assert.AreEqual(PreProcessControlState.MessageProcessed, timeline.PreProcessControlMessage(ref message));
            Assert.AreEqual(1, playbackRequests);
            Assert.AreEqual(1, script.Actions.Count);
            form.Close();
        });
    }

    [TestMethod]
    public void ZoomAndScroll_StayWithinDurationAndViewportBounds()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            TimelineTestSnapshots.Render(timeline, new Funscript());
            timeline.UpdateDuration(120);
            form.Show();
            var scrollbar = timeline.Controls.OfType<HScrollBar>().Single();

            timeline.PixelsPerSecond = 0.0001;
            Assert.AreEqual(timeline.MinPixelsPerSecond, timeline.PixelsPerSecond, 0.000001);
            Assert.IsTrue(scrollbar.Value <= scrollbar.Maximum - scrollbar.LargeChange);

            timeline.PixelsPerSecond = double.MaxValue;
            Assert.AreEqual(timeline.MaxPixelsPerSecond, timeline.PixelsPerSecond, 0.000001);
            timeline.ZoomByWheel(12000, timeline.ClientSize.Width / 2);
            Assert.AreEqual(timeline.MaxPixelsPerSecond, timeline.PixelsPerSecond, 0.000001);
            Assert.IsTrue(scrollbar.Value >= 0);
            Assert.IsTrue(scrollbar.Value <= scrollbar.Maximum - scrollbar.LargeChange);

            timeline.ZoomByWheel(-12000, timeline.ClientSize.Width / 2);
            Assert.AreEqual(timeline.MinPixelsPerSecond, timeline.PixelsPerSecond, 0.000001);
            Assert.IsTrue(scrollbar.Value >= 0);
            Assert.IsTrue(scrollbar.Value <= scrollbar.Maximum - scrollbar.LargeChange);

            timeline.PixelsPerSecond = 50;
            timeline.UpdateDuration(10);
            Assert.AreEqual(timeline.MinPixelsPerSecond, timeline.PixelsPerSecond, 0.000001);
            Assert.IsTrue(scrollbar.Value <= scrollbar.Maximum - scrollbar.LargeChange);
            form.Close();
        });
    }

    [TestMethod]
    public void LongMediaDuration_ScalesScrollbarValuesWithoutOverflow()
    {
        RunSta(() =>
        {
            using var timeline = new TimelineControl { Size = new Size(1040, 200) };
            TimelineTestSnapshots.Render(timeline, new Funscript());
            timeline.UpdateDuration(3_000_000);
            timeline.PixelsPerSecond = 100;
            var scrollbar = timeline.Controls.OfType<HScrollBar>().Single();

            Assert.IsTrue(scrollbar.Maximum > 0);
            Assert.IsTrue(scrollbar.Maximum <= int.MaxValue);
            Assert.IsTrue(scrollbar.LargeChange > 0 && scrollbar.LargeChange <= scrollbar.Maximum);
            Assert.IsTrue(scrollbar.SmallChange > 0 && scrollbar.SmallChange <= scrollbar.Maximum);

            timeline.SetPlayhead(2_000_000, followPlayback: true);

            Assert.IsTrue(scrollbar.Value >= 0 && scrollbar.Value <= scrollbar.Maximum - scrollbar.LargeChange);
            Assert.AreEqual(100.0, timeline.PixelsPerSecond);
            timeline.UpdateDuration(double.PositiveInfinity);
            Assert.IsTrue(scrollbar.Value >= 0 && scrollbar.Value <= scrollbar.Maximum - scrollbar.LargeChange);
        });
    }

    [TestMethod]
    public void DeleteDuringActionDrag_EndsDragAndCannotMutateNextAction()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            var script = new Funscript();
            script.AddOrReplace(new FunscriptAction(5000, 50));
            script.AddOrReplace(new FunscriptAction(30000, 80));
            using var application = new EditorApplication(createDocument: () => script);
            var session = application.CreateSession();
            _ = session.State;
            timeline.BindCommands(session);
            TimelineTestSnapshots.Render(session, timeline);
            form.Show();
            timeline.PixelsPerSecond = 100;
            timeline.SetPlayheadAtFollowAnchor(5);

            var x = TimelineX(timeline, 5);
            var trackTop = timeline.Padding.Top + 10;
            var trackBottom = timeline.Height - timeline.Padding.Bottom - 24 - 10;
            var y = (int)Math.Round(trackBottom - 0.5 * (trackBottom - trackTop));
            void Mouse(string method, MouseEventArgs args) => typeof(TimelineControl)
                .GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [args]);

            Mouse("OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, x, y, 0));
            Mouse("OnMouseMove", new MouseEventArgs(MouseButtons.Left, 1, x + 20, y - 10, 0));
            Assert.AreEqual(new FunscriptAction(5000, 50), script.Actions[0], "Dragging changes only the local preview until release.");

            typeof(TimelineControl).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [new KeyEventArgs(Keys.Delete)]);
            Assert.AreEqual(1, script.Actions.Count);
            Assert.AreEqual(new FunscriptAction(30000, 80), script.Actions[0]);

            Mouse("OnMouseMove", new MouseEventArgs(MouseButtons.Left, 1, x + 300, y - 20, 0));
            Mouse("OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, x + 300, y - 20, 0));
            Assert.AreEqual(1, script.Actions.Count);
            Assert.AreEqual(new FunscriptAction(30000, 80), script.Actions[0]);
            Assert.IsTrue(session.State.SelectionHistory.CanUndo);
            form.Close();
        });
    }

    [TestMethod]
    public void LosingMouseCaptureDuringActionDragCancelsPreviewAndPreventsCommit()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            var script = new Funscript();
            script.AddOrReplace(new FunscriptAction(5000, 50));
            script.AddOrReplace(new FunscriptAction(30000, 80));
            using var application = new EditorApplication(createDocument: () => script);
            var session = application.CreateSession();
            _ = session.State;
            timeline.BindCommands(session);
            TimelineTestSnapshots.Render(session, timeline);
            form.Show();
            timeline.PixelsPerSecond = 100;
            timeline.SetPlayheadAtFollowAnchor(5);

            var x = TimelineX(timeline, 5);
            var trackTop = timeline.Padding.Top + 10;
            var trackBottom = timeline.Height - timeline.Padding.Bottom - 24 - 10;
            var y = (int)Math.Round(trackBottom - 0.5 * (trackBottom - trackTop));
            void Mouse(string method, int mouseX, int mouseY) => typeof(TimelineControl)
                .GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [new MouseEventArgs(MouseButtons.Left, 1, mouseX, mouseY, 0)]);

            Mouse("OnMouseDown", x, y);
            Mouse("OnMouseMove", x + 20, y - 10);
            Assert.IsFalse(session.State.SelectionHistory.CanUndo,
                "An in-progress drag must remain only a preview before capture is lost.");

            typeof(TimelineControl).GetMethod("OnMouseCaptureChanged",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [EventArgs.Empty]);
            Mouse("OnMouseMove", x + 200, y - 20);
            Mouse("OnMouseUp", x + 200, y - 20);

            CollectionAssert.AreEqual(
                new[] { new FunscriptAction(5000, 50), new FunscriptAction(30000, 80) }, script.Actions.ToArray());
            Assert.IsFalse(session.State.SelectionHistory.CanUndo,
                "Losing capture cancels the preview, so the later release cannot commit a move.");
            form.Close();
        });
    }

    [TestMethod]
    public void CompletedActionDragCommitsAsOneUndoableMove()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            var script = new Funscript();
            script.AddOrReplace(new FunscriptAction(5000, 50));
            script.AddOrReplace(new FunscriptAction(30000, 80));
            using var application = new EditorApplication(createDocument: () => script);
            var session = application.CreateSession();
            _ = session.State;
            timeline.BindCommands(session);
            TimelineTestSnapshots.Render(session, timeline);
            form.Show();
            timeline.PixelsPerSecond = 100;
            timeline.SetPlayheadAtFollowAnchor(5);

            var x = TimelineX(timeline, 5);
            var trackTop = timeline.Padding.Top + 10;
            var trackBottom = timeline.Height - timeline.Padding.Bottom - 24 - 10;
            var y = (int)Math.Round(trackBottom - 0.5 * (trackBottom - trackTop));
            void Mouse(string method, MouseButtons button, int mouseX, int mouseY) => typeof(TimelineControl)
                .GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [new MouseEventArgs(button, 1, mouseX, mouseY, 0)]);

            Mouse("OnMouseDown", MouseButtons.Left, x, y);
            Mouse("OnMouseMove", MouseButtons.Left, x + 20, y - 10);
            Assert.AreEqual(new FunscriptAction(5000, 50), script.Actions[0], "The document stays unchanged during preview.");
            Mouse("OnMouseUp", MouseButtons.Left, x + 20, y - 10);

            Assert.AreEqual(new FunscriptAction(5200, 56), script.Actions[0]);
            Assert.IsTrue(session.State.SelectionHistory.CanUndo);
            Assert.IsTrue(session.Dispatch(new UndoTimelineCommand(session.State.Document.Revision)));
            Assert.AreEqual(new FunscriptAction(5000, 50), script.Actions[0], "One undo reverts the completed gesture as a single move.");
            Assert.IsFalse(session.State.SelectionHistory.CanUndo);
            form.Close();
        });
    }

    [TestMethod]
    public void StaleActionHitAbortsWhenSelectionDispatchRendersReplacementDocument()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            var script = new Funscript();
            script.AddOrReplace(new FunscriptAction(1000, 50));
            script.AddOrReplace(new FunscriptAction(2000, 80));
            using var application = new EditorApplication(createDocument: () => script);
            var session = application.CreateSession();
            _ = session.State;
            timeline.BindCommands(session);
            TimelineTestSnapshots.Render(session, timeline);
            form.Show();
            timeline.PixelsPerSecond = 100;

            // Keep the view on its old snapshot until the stale select command is
            // dispatched. That dispatch renders the replacement empty document.
            Assert.IsTrue(session.NewDocument(DocumentPromptAnswer.DiscardChanges).Succeeded);
            var x = TimelineX(timeline, 1);
            var trackTop = timeline.Padding.Top + 10;
            var trackBottom = timeline.Height - timeline.Padding.Bottom - 24 - 10;
            var y = (int)Math.Round(trackBottom - 0.5 * (trackBottom - trackTop));

            timeline.HandleMouseDown(new MouseEventArgs(MouseButtons.Left, 1, x, y, 0), Keys.None);

            Assert.AreEqual(0, session.State.Document.Actions.Count);
            Assert.IsNull(GetField<int?>(timeline, "_draggingIndex"));
            Assert.IsNull(GetField<FunscriptAction[]>(timeline, "_dragBefore"));
            form.Close();
        });
    }

    [TestMethod]
    public void DeleteAfterReplacementCancelsStaleDragBeforeUsingSelection()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            var script = new Funscript();
            script.AddOrReplace(new FunscriptAction(1000, 50));
            script.AddOrReplace(new FunscriptAction(2000, 80));
            using var application = new EditorApplication(createDocument: () => script);
            var session = application.CreateSession();
            _ = session.State;
            timeline.BindCommands(session);
            TimelineTestSnapshots.Render(session, timeline);
            form.Show();
            timeline.PixelsPerSecond = 100;

            var x = TimelineX(timeline, 1);
            var trackTop = timeline.Padding.Top + 10;
            var trackBottom = timeline.Height - timeline.Padding.Bottom - 24 - 10;
            var y = (int)Math.Round(trackBottom - 0.5 * (trackBottom - trackTop));
            void Mouse(string method, int mouseX, int mouseY) => typeof(TimelineControl)
                .GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [new MouseEventArgs(MouseButtons.Left, 1, mouseX, mouseY, 0)]);

            Mouse("OnMouseDown", x, y);
            Mouse("OnMouseMove", x + 20, y - 10);
            Assert.AreEqual(0, GetField<int?>(timeline, "_draggingIndex"));

            Assert.IsTrue(session.NewDocument(DocumentPromptAnswer.DiscardChanges).Succeeded);
            Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(500, 40, SelectResult: false,
                session.State.Document.Revision)));

            typeof(TimelineControl).GetMethod("OnKeyDown",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [new KeyEventArgs(Keys.Delete)]);

            CollectionAssert.AreEqual(new[] { new FunscriptAction(500, 40) }, session.State.Document.Actions.ToArray());
            Assert.IsNull(GetField<int?>(timeline, "_draggingIndex"));
            form.Close();
        });
    }

    [TestMethod]
    public void UndoDuringActionDragFinalizesAndUndoesTheActiveGesture()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            var script = new Funscript();
            script.AddOrReplace(new FunscriptAction(5000, 50));
            script.AddOrReplace(new FunscriptAction(30000, 80));
            using var application = new EditorApplication(createDocument: () => script);
            var session = application.CreateSession();
            _ = session.State;
            timeline.BindCommands(session);
            TimelineTestSnapshots.Render(session, timeline);
            form.Show();
            timeline.PixelsPerSecond = 100;
            timeline.SetPlayheadAtFollowAnchor(5);

            var x = TimelineX(timeline, 5);
            var trackTop = timeline.Padding.Top + 10;
            var trackBottom = timeline.Height - timeline.Padding.Bottom - 24 - 10;
            var y = (int)Math.Round(trackBottom - 0.5 * (trackBottom - trackTop));
            void Mouse(string method, MouseButtons button, int mouseX, int mouseY) => typeof(TimelineControl)
                .GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [new MouseEventArgs(button, 1, mouseX, mouseY, 0)]);

            Mouse("OnMouseDown", MouseButtons.Left, x, y);
            Mouse("OnMouseMove", MouseButtons.Left, x + 20, y - 10);
            Assert.IsFalse(session.State.SelectionHistory.CanUndo,
                "The drag is still a preview until the history shortcut finalizes it.");

            Assert.IsTrue(timeline.DispatchHistoryCommand(undo: true));
            Assert.AreEqual(new FunscriptAction(5000, 50), script.Actions[0],
                "Undo should act on the just-finalized drag, not an earlier history entry.");
            Assert.IsTrue(session.State.SelectionHistory.CanRedo);

            Mouse("OnMouseUp", MouseButtons.Left, x + 20, y - 10);
            Assert.AreEqual(new FunscriptAction(5000, 50), script.Actions[0],
                "The later mouse release must not commit the canceled-by-undo preview again.");
            form.Close();
        });
    }

    [TestMethod]
    public void Routing_UnfocusedTimelineDoesNotConsumePositionKey()
    {
        RunSta(() =>
        {
            using var form = new Form();
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            var other = new TextBox();
            form.Controls.Add(timeline);
            form.Controls.Add(other);
            var script = new Funscript();
            TimelineTestSnapshots.Render(timeline, script);
            form.Show();
            other.Focus();
            var message = Message.Create(timeline.Handle, 0x0100, (IntPtr)Keys.D1, (IntPtr)KeyData(0x02));

            timeline.PreProcessControlMessage(ref message);
            Assert.AreEqual(0, script.Actions.Count);
            Assert.IsFalse(timeline.Focused);
            form.Close();
        });
    }

    [TestMethod]
    public void Insertion_ValidatesRangeAndClampsPlayheadOnEmptyDocument()
    {
        RunSta(() =>
        {
            var script = new Funscript();
            using var timeline = new TimelineControl();
            using var application = new EditorApplication(createDocument: () => script);
            var session = application.CreateSession();
            _ = session.State;
            timeline.BindCommands(session);
            TimelineTestSnapshots.Render(session, timeline);
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => timeline.InsertPositionAtPlayhead(-1));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => timeline.InsertPositionAtPlayhead(101));
            Assert.AreEqual(0, script.Actions.Count);
            Assert.IsFalse(session.State.SelectionHistory.CanUndo);
            timeline.SetPlayhead(-1);
            timeline.InsertPositionAtPlayhead(0);
            Assert.AreEqual(new FunscriptAction(0, 0), script.Actions[0]);
            timeline.SetPlayhead(100);
            timeline.InsertPositionAtPlayhead(100);
            Assert.AreEqual(new FunscriptAction(60000, 100), script.Actions[1]);
        });
    }

    [TestMethod]
    public void MiddleDrag_PansAndClampsWithoutSeekingOrEditing()
    {
        RunSta(() =>
        {
            using var form = new Form();
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            var script = new Funscript();
            script.AddOrReplace(new FunscriptAction(0, 0));
            script.AddOrReplace(new FunscriptAction(60000, 100));
            TimelineTestSnapshots.Render(timeline, script);
            form.Show();
            timeline.PixelsPerSecond = 100;
            timeline.SetPlayhead(12);
            var seeks = 0;
            timeline.SeekRequested += _ => seeks++;
            var scrollbar = timeline.Controls.OfType<HScrollBar>().Single();
            void Mouse(string method, MouseButtons button, int x) =>
                typeof(TimelineControl).GetMethod(method,
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(timeline, [new MouseEventArgs(button, 1, x, 30, 0)]);

            Mouse("OnMouseDown", MouseButtons.Middle, 150);
            Assert.IsTrue(timeline.Capture);
            var initialOffset = scrollbar.Value;
            Mouse("OnMouseMove", MouseButtons.Middle, 50);
            Assert.AreEqual(initialOffset + 1000, scrollbar.Value);
            Mouse("OnMouseMove", MouseButtons.Middle, -100000);
            Assert.IsTrue(scrollbar.Value > 1000);
            var end = scrollbar.Value;
            Mouse("OnMouseMove", MouseButtons.Middle, -200000);
            Assert.AreEqual(end, scrollbar.Value);
            Mouse("OnMouseMove", MouseButtons.Middle, 100000);
            Assert.AreEqual(0, scrollbar.Value);
            Mouse("OnMouseUp", MouseButtons.Middle, 100000);
            Assert.IsFalse(timeline.Capture);
            Mouse("OnMouseMove", MouseButtons.None, 50);
            Assert.AreEqual(0, scrollbar.Value);

            Mouse("OnMouseDown", MouseButtons.Middle, 150);
            timeline.Capture = false;
            Mouse("OnMouseMove", MouseButtons.None, 50);
            Assert.AreEqual(0, scrollbar.Value);
            Assert.AreEqual(12.0, timeline.PlayheadSeconds);
            Assert.AreEqual(0, seeks);
            Assert.AreEqual(2, script.Actions.Count);
            form.Close();
        });
    }

    [TestMethod]
    public void ReplacingDocumentEndsActiveMiddleButtonPanWithoutChangingFollowAnchor()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            var script = new Funscript();
            script.AddOrReplace(new FunscriptAction(0, 0));
            script.AddOrReplace(new FunscriptAction(60000, 100));
            using var application = new EditorApplication(createDocument: () => script);
            var session = application.CreateSession();
            timeline.BindCommands(session);
            timeline.RenderState(session.State);
            form.Show();
            timeline.PixelsPerSecond = 100;
            timeline.SetFollowAnchorX(timeline.Padding.Left + 150);
            var initialAnchor = timeline.FollowAnchorX;
            var scrollbar = timeline.Controls.OfType<HScrollBar>().Single();
            void Mouse(string method, MouseButtons button, int x) => typeof(TimelineControl)
                .GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [new MouseEventArgs(button, 1, x, 30, 0)]);

            Mouse("OnMouseDown", MouseButtons.Middle, 150);
            Mouse("OnMouseMove", MouseButtons.Middle, 50);
            Assert.IsTrue(timeline.Capture);
            Assert.IsTrue(GetField<int?>(timeline, "_panStartX").HasValue);

            Assert.IsTrue(session.NewDocument(DocumentPromptAnswer.DiscardChanges).Succeeded);
            timeline.RenderState(session.State);

            Assert.IsFalse(timeline.Capture);
            Assert.IsNull(GetField<int?>(timeline, "_panStartX"));
            Assert.AreEqual(initialAnchor, timeline.FollowAnchorX);
            var afterReplacement = scrollbar.Value;
            Mouse("OnMouseMove", MouseButtons.None, 10);
            Assert.AreEqual(afterReplacement, scrollbar.Value,
                "Mouse movement after document replacement must not continue the previous pan.");
            form.Close();
        });
    }

    [TestMethod]
    public void ShiftLeftDrag_PansAndClampsWithoutSeekingOrEditing()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            var script = new Funscript();
            script.AddOrReplace(new FunscriptAction(0, 0));
            script.AddOrReplace(new FunscriptAction(60000, 100));
            TimelineTestSnapshots.Render(timeline, script);
            form.Show();
            timeline.PixelsPerSecond = 100;
            var scrollbar = timeline.Controls.OfType<HScrollBar>().Single();
            var seeks = 0;
            timeline.SeekRequested += _ => seeks++;
            var start = new MouseEventArgs(MouseButtons.Left, 1, 500, 30, 0);
            var actionPoint = new MouseEventArgs(
                MouseButtons.Left, 1, TimelineX(timeline, 0),
                timeline.Height - timeline.Padding.Bottom - 24 - 10, 0);

            Assert.IsFalse(timeline.TryStartShiftPan(actionPoint, Keys.Shift));
            Assert.IsFalse(timeline.TryStartShiftPan(start, Keys.None));
            timeline.SetPlayhead(30, followPlayback: true);
            var initialOffset = scrollbar.Value;
            Assert.IsTrue(timeline.TryStartShiftPan(start, Keys.Shift));
            Assert.IsTrue(timeline.Capture);
            Assert.IsTrue(timeline.UpdatePan(400, Keys.Shift));
            Assert.AreEqual(initialOffset + 1000, scrollbar.Value);

            Assert.IsTrue(timeline.UpdatePan(-100000, Keys.Shift));
            Assert.AreEqual(scrollbar.Maximum - scrollbar.LargeChange, scrollbar.Value);
            Assert.IsTrue(timeline.UpdatePan(100000, Keys.Shift));
            Assert.AreEqual(0, scrollbar.Value);
            typeof(TimelineControl).GetMethod("OnMouseUp",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [new MouseEventArgs(MouseButtons.Left, 1, 100000, 30, 0)]);
            Assert.IsFalse(timeline.Capture);

            Assert.AreEqual(100.0, timeline.PixelsPerSecond);
            Assert.AreEqual(30.0, timeline.PlayheadSeconds);
            Assert.AreEqual(0, seeks);
            Assert.AreEqual(2, script.Actions.Count);
            form.Close();
        });
    }

    [TestMethod]
    public void ShiftLeftOnActionPoint_StillEditsTheAction()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            var script = new Funscript();
            script.AddOrReplace(new FunscriptAction(1000, 50));
            script.AddOrReplace(new FunscriptAction(60000, 100));
            using var application = new EditorApplication(createDocument: () => script);
            var session = application.CreateSession();
            _ = session.State;
            timeline.BindCommands(session);
            TimelineTestSnapshots.Render(session, timeline);
            form.Show();
            timeline.PixelsPerSecond = 100;
            var trackBottom = timeline.Height - timeline.Padding.Bottom - 24 - 10;
            var trackTop = timeline.Padding.Top + 10;
            var x = TimelineX(timeline, 1);
            var y = (int)Math.Round(trackBottom - (trackBottom - trackTop) / 2.0);
            var down = new MouseEventArgs(MouseButtons.Left, 1, x, y, 0);
            var seeks = 0;
            timeline.SeekRequested += _ => seeks++;

            timeline.HandleMouseDown(down, Keys.Shift);
            Assert.IsFalse(timeline.UpdatePan(x + 20, Keys.Shift));
            typeof(TimelineControl).GetMethod("OnMouseMove",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [new MouseEventArgs(MouseButtons.Left, 1, x + 20, y, 0)]);
            typeof(TimelineControl).GetMethod("OnMouseUp",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [new MouseEventArgs(MouseButtons.Left, 1, x + 20, y, 0)]);

            Assert.AreEqual(1200, script.Actions[0].At);
            Assert.IsTrue(session.State.SelectionHistory.CanUndo);
            Assert.AreEqual(0, seeks);
            form.Close();
        });
    }

    [TestMethod]
    public void ShiftPan_EndsWhenModifierIsReleasedOrCaptureIsLost()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            TimelineTestSnapshots.Render(timeline, new Funscript());
            form.Show();
            timeline.PixelsPerSecond = 100;
            var scrollbar = timeline.Controls.OfType<HScrollBar>().Single();
            var start = new MouseEventArgs(MouseButtons.Left, 1, 500, 30, 0);

            Assert.IsTrue(timeline.TryStartShiftPan(start, Keys.Shift));
            Assert.IsTrue(timeline.UpdatePan(400, Keys.Shift));
            var offsetAfterMove = scrollbar.Value;
            Assert.IsTrue(timeline.UpdatePan(399, Keys.None));
            Assert.IsFalse(timeline.Capture);
            Assert.IsFalse(timeline.UpdatePan(300, Keys.Shift));
            Assert.AreEqual(offsetAfterMove, scrollbar.Value);

            Assert.IsTrue(timeline.TryStartShiftPan(start, Keys.Shift));
            Assert.IsTrue(timeline.UpdatePan(400, Keys.Shift));
            offsetAfterMove = scrollbar.Value;
            timeline.Capture = false;
            Assert.IsFalse(timeline.Capture);
            Assert.IsFalse(timeline.UpdatePan(300, Keys.Shift));
            Assert.AreEqual(offsetAfterMove, scrollbar.Value);
            form.Close();
        });
    }

    [TestMethod]
    public void PlaybackFollow_HoldsTheActiveAnchorOnEveryUpdateAndPreservesZoom()
    {
        RunSta(() =>
        {
            using var timeline = new TimelineControl { Size = new Size(1040, 200) };
            var script = new Funscript();
            TimelineTestSnapshots.Render(timeline, script);
            timeline.PixelsPerSecond = 100;
            var scrollbar = timeline.Controls.OfType<HScrollBar>().Single();
            var seeks = 0;
            timeline.SeekRequested += _ => seeks++;
            var anchorX = timeline.FollowAnchorX;
            var anchorOffsetSeconds = (anchorX - timeline.Padding.Left) / timeline.PixelsPerSecond;
            timeline.SetPlayhead(9.9, followPlayback: true);
            Assert.AreEqual(ScrollbarValueForViewStart(timeline, 9.9 - anchorOffsetSeconds), scrollbar.Value);
            timeline.SetPlayhead(10, followPlayback: true);
            Assert.AreEqual(ScrollbarValueForViewStart(timeline, 10 - anchorOffsetSeconds), scrollbar.Value);
            timeline.SetPlayhead(14.9, followPlayback: true);
            Assert.AreEqual(ScrollbarValueForViewStart(timeline, 14.9 - anchorOffsetSeconds), scrollbar.Value);
            timeline.SetPlayhead(15, followPlayback: true);
            Assert.AreEqual(ScrollbarValueForViewStart(timeline, 15 - anchorOffsetSeconds), scrollbar.Value);
            timeline.SetPlayhead(40);
            Assert.AreEqual(ScrollbarValueForViewStart(timeline, 15 - anchorOffsetSeconds), scrollbar.Value,
                "A passive position update must not move the viewport.");
            timeline.SetPlayhead(59, followPlayback: true);
            Assert.AreEqual(ScrollbarValueForViewStart(timeline, 59 - anchorOffsetSeconds), scrollbar.Value);
            timeline.SetPlayhead(1);
            Assert.AreEqual(ScrollbarValueForViewStart(timeline, 59 - anchorOffsetSeconds), scrollbar.Value);
            timeline.SetPlayhead(55, followPlayback: true);
            Assert.AreEqual(ScrollbarValueForViewStart(timeline, 55 - anchorOffsetSeconds), scrollbar.Value);
            timeline.SetPlayhead(49, followPlayback: true);
            Assert.AreEqual(ScrollbarValueForViewStart(timeline, 49 - anchorOffsetSeconds), scrollbar.Value);
            timeline.SetPlayhead(0, followPlayback: true);
            Assert.AreEqual(ScrollbarValueForViewStart(timeline, -anchorOffsetSeconds), scrollbar.Value);
            Assert.AreEqual(100.0, timeline.PixelsPerSecond);
            Assert.AreEqual(0.0, timeline.PlayheadSeconds);
            Assert.AreEqual(0, seeks);
            Assert.AreEqual(0, script.Actions.Count);

            var offscreenAnchorX = timeline.Padding.Left - 80;
            timeline.SetFollowAnchorX(offscreenAnchorX);
            timeline.SetPlayhead(20, followPlayback: true);
            var offscreenViewStart = 20 - (offscreenAnchorX - timeline.Padding.Left) / timeline.PixelsPerSecond;
            Assert.AreEqual(ScrollbarValueForViewStart(timeline, offscreenViewStart), scrollbar.Value);
            Assert.IsTrue(timeline.PlayheadSeconds < ViewStartSeconds(timeline),
                "An offscreen anchor must remain offscreen while follow continues.");
            timeline.SetPlayhead(21, followPlayback: true);
            Assert.AreEqual(ScrollbarValueForViewStart(timeline, offscreenViewStart + 1), scrollbar.Value,
                "The viewport should scroll by one movie second at unchanged zoom.");
            Assert.AreEqual(offscreenAnchorX, timeline.FollowAnchorX);
            Assert.AreEqual(100.0, timeline.PixelsPerSecond);
        });
    }

    [TestMethod]
    public void PlaybackFollow_ManualPanSetsOffscreenAnchorAndKeepsScrollingAtMovieSpeed()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            TimelineTestSnapshots.Render(timeline, new Funscript());
            form.Show();
            timeline.PixelsPerSecond = 100;
            var scrollbar = timeline.Controls.OfType<HScrollBar>().Single();

            timeline.SetPlayhead(30, followPlayback: true);
            Assert.IsTrue(timeline.TryStartShiftPan(
                new MouseEventArgs(MouseButtons.Left, 1, 500, 30, 0), Keys.Shift));
            Assert.IsTrue(timeline.UpdatePan(-500, Keys.Shift));
            typeof(TimelineControl).GetMethod("OnMouseUp",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [new MouseEventArgs(MouseButtons.Left, 1, -500, 30, 0)]);
            var manuallyPannedOffset = scrollbar.Value;
            Assert.IsTrue(manuallyPannedOffset > 40000);
            var panAnchorX = timeline.FollowAnchorX;
            Assert.IsTrue(panAnchorX < timeline.Padding.Left,
                "The pan should place the playhead's anchor outside the visible track.");

            timeline.SetPlayhead(31, followPlayback: true);
            var expectedStart = 31 - (panAnchorX - timeline.Padding.Left) / timeline.PixelsPerSecond;
            Assert.AreEqual(ScrollbarValueForViewStart(timeline, expectedStart), scrollbar.Value,
                "The waveform should continue scrolling while the playhead remains offscreen.");
            timeline.SetPlayhead(32, followPlayback: true);
            Assert.AreEqual(ScrollbarValueForViewStart(timeline, expectedStart + 1), scrollbar.Value,
                "A one-second position change should move the view by one second.");
            Assert.AreEqual(100.0, timeline.PixelsPerSecond);
            form.Close();
        });
    }

    [TestMethod]
    public void ScrubAndCenterPlayhead_UpdateAnchorWithoutExtraSeekOrZoomChange()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            TimelineTestSnapshots.Render(timeline, new Funscript());
            timeline.UpdateDuration(60);
            form.Show();
            timeline.PixelsPerSecond = 100;
            var seeks = new List<double>();
            timeline.SeekRequested += seeks.Add;
            var start = new MouseEventArgs(MouseButtons.Left, 1, 250, 30, 0);
            timeline.HandleMouseDown(start, Keys.None);
            typeof(TimelineControl).GetMethod("OnMouseMove",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [new MouseEventArgs(MouseButtons.Left, 1, 300, 30, 0)]);
            var playheadAtRelease = timeline.PlayheadSeconds;
            typeof(TimelineControl).GetMethod("OnMouseUp",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(timeline, [new MouseEventArgs(MouseButtons.Left, 1, 320, 30, 0)]);

            Assert.AreEqual(320.0, timeline.FollowAnchorX);
            Assert.AreEqual(playheadAtRelease, timeline.PlayheadSeconds);
            Assert.AreEqual(2, seeks.Count, "Mouse-up should not send a duplicate seek.");
            Assert.AreEqual(100.0, timeline.PixelsPerSecond);

            timeline.CenterPlayhead();
            Assert.AreEqual(timeline.Padding.Left + (timeline.ClientSize.Width - timeline.Padding.Horizontal - 40.0) / 2,
                timeline.FollowAnchorX, 0.001);
            Assert.AreEqual(100.0, timeline.PixelsPerSecond);
            Assert.AreEqual(ScrollbarValueForViewStart(timeline,
                    timeline.PlayheadSeconds - (timeline.FollowAnchorX - timeline.Padding.Left) / timeline.PixelsPerSecond),
                timeline.Controls.OfType<HScrollBar>().Single().Value);
            Assert.AreEqual(2, seeks.Count, "Centering the playhead must not seek mpv.");
            form.Close();
        });
    }

    [TestMethod]
    public void Zoom_ReanchorsAtThePlayheadsResultingScreenPosition()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            var script = new Funscript();
            script.AddOrReplace(new FunscriptAction(1000, 20));
            script.AddOrReplace(new FunscriptAction(30000, 80));
            TimelineTestSnapshots.Render(timeline, script);
            timeline.UpdateDuration(60);
            form.Show();
            timeline.PixelsPerSecond = 100;
            timeline.SetPlayheadAtFollowAnchor(20);
            timeline.SetPlayhead(25);
            var seeks = 0;
            timeline.SeekRequested += _ => seeks++;

            timeline.ZoomByWheel(120, timeline.Padding.Left + 300);

            var resultingPlayheadX = timeline.Padding.Left
                + (timeline.PlayheadSeconds - ViewStartSeconds(timeline)) * timeline.PixelsPerSecond;
            Assert.AreEqual(resultingPlayheadX, timeline.FollowAnchorX, 0.1,
                "The scrollbar exposes time to the nearest millisecond.");
            Assert.AreEqual(25.0, timeline.PlayheadSeconds);
            Assert.AreEqual(115.0, timeline.PixelsPerSecond, 0.001);
            Assert.AreEqual(0, seeks);
            CollectionAssert.AreEqual(new[] { new FunscriptAction(1000, 20), new FunscriptAction(30000, 80) }, script.Actions.ToArray());
            form.Close();
        });
    }

    [TestMethod]
    public void OutOfMovieRegions_AreDimmedAndMovieBoundaryLinesAreDrawn()
    {
        RunSta(() =>
        {
            using var form = new Form { ClientSize = new Size(1040, 200) };
            using var timeline = new TimelineControl { Dock = DockStyle.Fill };
            form.Controls.Add(timeline);
            TimelineTestSnapshots.Render(timeline, new Funscript());
            timeline.UpdateDuration(30);
            form.Show();
            timeline.PixelsPerSecond = 100;
            timeline.SetPlayheadAtFollowAnchor(0);
            timeline.SetPlayhead(1);

            using var bitmap = new Bitmap(timeline.Width, timeline.Height);
            timeline.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            var outside = bitmap.GetPixel(timeline.Padding.Left + 8, timeline.Padding.Top + 14);
            var inside = bitmap.GetPixel((int)Math.Round(timeline.FollowAnchorX + 100), timeline.Padding.Top + 14);
            Assert.IsTrue(outside.R < inside.R,
                $"Out-of-movie area should be dimmed by a translucent overlay (outside={outside}, inside={inside}).");
            Assert.IsTrue(ContainsBoundaryColor(bitmap, (int)Math.Round(timeline.FollowAnchorX), timeline),
                "The movie-start line should be visible.");

            timeline.SetPlayheadAtFollowAnchor(30);
            timeline.SetPlayhead(29);
            timeline.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            Assert.IsTrue(ContainsBoundaryColor(bitmap, (int)Math.Round(timeline.FollowAnchorX), timeline),
                "The movie-end line should be visible.");
        });
    }

    private static bool ContainsBoundaryColor(Bitmap bitmap, int x, TimelineControl timeline)
    {
        var expected = SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(255, 205, 90);
        for (var sampleX = Math.Max(0, x - 2); sampleX <= Math.Min(bitmap.Width - 1, x + 2); sampleX++)
        for (var y = timeline.Padding.Top + 10; y < timeline.Height - timeline.Padding.Bottom - 24; y++)
        {
            var actual = bitmap.GetPixel(sampleX, y);
            if (Math.Abs(actual.R - expected.R) <= 4
                && Math.Abs(actual.G - expected.G) <= 4
                && Math.Abs(actual.B - expected.B) <= 4)
                return true;
        }
        return false;
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
