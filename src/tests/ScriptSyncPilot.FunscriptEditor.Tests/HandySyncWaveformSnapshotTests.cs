using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncWaveformSnapshotTests
{
    [TestMethod]
    public void PublishedWaveformIsDetachedAndCannotMutateTheSelectedScript()
    {
        var script = Script();
        using var session = Create(_ => script);
        session.LoadScript("first");
        var waveform = session.State.Current.Waveform!;
        var original = script.Actions.ToArray();
        CollectionAssert.AreEqual(original, waveform.Actions.ToArray());
        Assert.AreNotSame(script.Actions, waveform.Actions);
        Assert.AreEqual(10d, waveform.DurationSeconds);
        Assert.AreEqual(SegmentSpeedScaleCalculator.FitToScript(original), waveform.FittedSpeedRange);
        var collection = (IList<FunscriptAction>)waveform.Actions;
        Assert.IsTrue(collection.IsReadOnly);
        Assert.ThrowsException<NotSupportedException>(() => collection[0] = new(0, 99));
        Assert.ThrowsException<NotSupportedException>(() => collection.Clear());
        CollectionAssert.AreEqual(original, session.SelectedScript!.Actions.ToArray());
        script.ReplaceActionsAtomically([new(0, 0), new(2000, 100)]);
        CollectionAssert.AreEqual(original, waveform.Actions.ToArray());
        Assert.AreEqual(10d, waveform.DurationSeconds);
    }

    [TestMethod]
    public void UpdatesAndRejectedLoadsReuseWaveformWhileEachAcceptedRevisionGetsANewSnapshot()
    {
        using var session = Create(path => path == "invalid" ? new() : Script());
        Assert.IsNull(session.State.Current.Waveform);
        session.LoadScript("first");
        var first = session.State.Current;
        for (var i = 0; i < 10; i++)
        {
            session.AcceptOffset(i);
            session.SetStatus($"Tick {i}");
            session.PublishViewState();
            Assert.AreSame(first.Waveform, session.State.Current.Waveform);
        }
        Assert.IsNull(session.LoadScript("invalid"));
        Assert.AreSame(first.Waveform, session.State.Current.Waveform);
        Assert.AreEqual(first.ScriptVersion, session.State.Current.ScriptVersion);
        session.LoadScript("first");
        Assert.AreNotSame(first.Waveform, session.State.Current.Waveform);
        Assert.AreEqual(first.ScriptVersion + 1, session.State.Current.ScriptVersion);
        CollectionAssert.AreEqual(first.Waveform!.Actions.ToArray(), session.State.Current.Waveform!.Actions.ToArray());
    }

    [TestMethod]
    public void HiddenAndLateViewsReceiveTheSameSnapshotWithoutPreparingAnotherCopy()
    {
        using var session = Create(_ => Script());
        var hidden = new View();
        using var registration = session.AttachView(hidden, visible: false);
        session.LoadScript("selected");
        var waveform = session.State.Current.Waveform;
        Assert.IsNotNull(waveform);
        var late = new View();
        using var lateRegistration = session.AttachView(late);
        registration.SetVisible(true);
        session.AcceptOffset(123);
        Assert.AreSame(waveform, hidden.States[^1].Waveform);
        Assert.AreSame(waveform, late.States[0].Waveform);
        Assert.IsTrue(late.States.All(state => ReferenceEquals(waveform, state.Waveform)));
    }

    [STATestMethod]
    public void MainFormRendersSessionSelectionAndIgnoresOldOrUnchangedWaveforms()
    {
        using var form = new ScriptSyncPilot.HandySync.MainForm(new AppSettings(), _ => throw new AssertFailedException(), _ => { });
        var waveform = Field<ScriptWaveformControl>(form, "_waveform");
        form.SessionController.SelectScript(Script(), "first");
        var first = form.SessionController.State.Current;
        Assert.AreEqual("first", Field<TextBox>(form, "_scriptPathBox").Text);
        Assert.AreSame(first.Waveform, Field<HandySyncWaveformData>(waveform, "_waveform"));
        waveform.SetPlayhead(4);
        form.SessionController.SetStatus("Updated status");
        Assert.AreEqual(4d, Field<double>(waveform, "_playheadSeconds"));
        form.SessionController.SelectScript(Script(), "second");
        var second = form.SessionController.State.Current;
        Assert.AreEqual(0d, Field<double>(waveform, "_playheadSeconds"));
        waveform.SetPlayhead(6);
        ((IHandySyncSessionView)form).OnSessionStateChanged(first);
        Assert.AreEqual("second", Field<TextBox>(form, "_scriptPathBox").Text);
        Assert.AreSame(second.Waveform, Field<HandySyncWaveformData>(waveform, "_waveform"));
        Assert.AreEqual(6d, Field<double>(waveform, "_playheadSeconds"));
    }

    [STATestMethod]
    public void ControlDrawsSnapshotAndRetainsMediaAxisSeekingAndSpeedPreferences()
    {
        using var control = new ScriptWaveformControl { Size = new(100, 30) };
        var data = new HandySyncWaveformData(Script().Actions);
        control.SetWaveform(data);
        control.ConfigureSpeedColoring(true, SegmentSpeedScaleMode.Manual, 0, 400);
        Assert.AreEqual(data.FittedSpeedRange, control.FittedSpeedRange);
        Assert.AreEqual(new SegmentSpeedColorRange(0, 400), control.ActiveSpeedRange);
        control.ConfigureSpeedColoring(true, SegmentSpeedScaleMode.FitToScript, 0, 400);
        Assert.AreEqual(data.FittedSpeedRange, control.ActiveSpeedRange);
        var seek = -1d;
        control.SeekRequested += seconds => seek = seconds;
        control.SetMediaDuration(20);
        Click(control, 50);
        Assert.AreEqual(10d, seek);
        control.SetWaveform(data);
        Assert.AreEqual(10d, Field<double>(control, "_playheadSeconds"));
        control.SetMediaDuration(0);
        Click(control, 50);
        Assert.AreEqual(5d, seek);
        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, control.ClientRectangle);
        control.SetWaveform(new HandySyncWaveformData([]));
        seek = -1;
        Click(control, 50);
        Assert.AreEqual(-1d, seek);
        control.DrawToBitmap(bitmap, control.ClientRectangle);
    }

    private static void Click(Control control, int x) => typeof(ScriptWaveformControl)
        .GetMethod("OnMouseDown", BindingFlags.Instance | BindingFlags.NonPublic)!
        .Invoke(control, [new MouseEventArgs(MouseButtons.Left, 1, x, 5, 0)]);
    private static T Field<T>(object target, string name) => (T)target.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static Funscript Script()
    {
        var script = new Funscript();
        script.ReplaceActionsAtomically([new(0, 10), new(1000, 90), new(10000, 20)]);
        return script;
    }
    private static HandySyncSessionController Create(Func<string, Funscript> parse) => new(new Host(), new(),
        () => throw new AssertFailedException(), () => throw new AssertFailedException(), loadScript: parse);
    private sealed class View : IHandySyncSessionView
    {
        public List<HandySyncSessionViewState> States { get; } = [];
        public void OnSessionStateChanged(HandySyncSessionViewState state) => States.Add(state);
        public void OnSessionLogMessage(string message) { }
    }
    private sealed class Host : IHandySyncSessionHost
    {
        public AppSettings Settings { get; } = new();
        public bool IsClosing => false;
        public CancellationToken LifetimeCancellation => CancellationToken.None;
        public void Post(Action callback) => throw new AssertFailedException("No form required.");
        public void Log(string message) { }
    }
}
