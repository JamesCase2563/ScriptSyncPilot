using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;
using EditorForm = ScriptSyncPilot.FunscriptEditor.MainForm;
using HandyForm = ScriptSyncPilot.HandySync.MainForm;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class MpvSessionReplacementTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [TestMethod]
    public void Editor_UsesMillisecondPrecisionWhenConfirmingSeekPosition()
    {
        Assert.IsFalse(EditorPlaybackWorkflow.IsPositionNearSeekTarget(5, 4), "A stale position before the target must not confirm it.");
        Assert.IsTrue(EditorPlaybackWorkflow.IsPositionNearSeekTarget(5, 5.0004), "A sub-millisecond difference is within seek precision.");
        Assert.IsFalse(EditorPlaybackWorkflow.IsPositionNearSeekTarget(5, 5.001), "A neighboring millisecond timestamp must remain distinguishable.");
        Assert.IsTrue(EditorPlaybackWorkflow.IsPositionNearSeekTarget(5, 4.9996), "A sub-millisecond difference is within seek precision.");
        Assert.IsFalse(EditorPlaybackWorkflow.IsPositionNearSeekTarget(5, 6), "A stale position after the target must not confirm it.");

        Assert.IsTrue(EditorPlaybackWorkflow.IsPositionNearSeekTarget(5, 5.016, 30), "A reported position within half a 30 fps frame confirms the seek.");
        Assert.IsFalse(EditorPlaybackWorkflow.IsPositionNearSeekTarget(5, 5.017, 30), "A position beyond half a frame does not confirm the seek.");
    }

    [TestMethod]
    public void Editor_UsesGenerationToRejectSupersededPausedSeekResults()
    {
        using var pipe = new MpvTestPipe();
        using var form = new EditorForm(new EditorSettings());
        var editorSession = GetField<EditorSession>(form, "_session");
        var timeline = (TimelineControl)GetField(form, "_timeline");
        Task.Run(() => editorSession.PlaybackWorkflow.AttachAsync(pipe.PipePath)).GetAwaiter().GetResult();
        var session = editorSession.PlaybackWorkflow.Session!;
        var workflow = editorSession.PlaybackWorkflow;
        var superseded = workflow.BeginSeek(session, 2.0)!;
        var current = workflow.BeginSeek(session, 3.0)!;
        timeline.SetPlayhead(3.0);

        Assert.IsFalse(workflow.IsCurrent(superseded),
            "An older seek generation must no longer own paused navigation state.");
        Assert.IsTrue(workflow.IsCurrent(current));
        Assert.IsFalse(workflow.ShouldApplyPosition(session),
            "An observation matching an older seek must not replace the newest paused navigation target.");
        Assert.AreEqual(3.0, timeline.PlayheadSeconds);
    }

    [STATestMethod]
    public void Editor_KeepsPausedNavigationCursorWhenMpvHasNotConfirmedSeek()
    {
        using var pipe = new MpvTestPipe();
        using var form = new EditorForm(new EditorSettings());
        var timeline = (TimelineControl)GetField(form, "_timeline");
        var editorSession = GetField<EditorSession>(form, "_session");
        Task.Run(() => editorSession.PlaybackWorkflow.AttachAsync(pipe.PipePath)).GetAwaiter().GetResult();
        var session = editorSession.PlaybackWorkflow.Session!;
        timeline.SetPlayhead(3.0);
        var workflow = editorSession.PlaybackWorkflow;
        var pending = workflow.BeginSeek(session, 3.0)!;
        Assert.IsTrue(workflow.IsCurrent(pending));
        Assert.AreEqual(3.0, timeline.PlayheadSeconds,
            "An unconfirmed mpv position must not roll the paused navigation cursor back.");
        Assert.IsFalse(workflow.ShouldApplyPosition(session));
    }

    [STATestMethod]
    public void Editor_DropsQueuedNotificationsAfterSessionReplacement()
    {
        using var stalePipe = new MpvTestPipe();
        using var currentPipe = new MpvTestPipe();
        using var form = new EditorForm(new EditorSettings());
        _ = form.Handle;
        var editorSession = GetField<EditorSession>(form, "_session");
        Task.Run(() => editorSession.PlaybackWorkflow.AttachAsync(stalePipe.PipePath)).GetAwaiter().GetResult();
        var staleSession = editorSession.PlaybackWorkflow.Session!;
        Observe(staleSession, "time-pos", "42");
        Observe(staleSession, "pause", "false");
        Observe(staleSession, "duration", "120");
        Observe(staleSession, "speed", "1.5");
        var staleSnapshot = editorSession.State;

        var timeline = (TimelineControl)GetField(form, "_timeline");
        var playPause = (Button)GetField(form, "_playPauseButton");
        var time = (Label)GetField(form, "_timeLabel");
        var speed = (Label)GetField(form, "_speedLabel");
        Task.Run(() => editorSession.PlaybackWorkflow.AttachAsync(currentPipe.PipePath)).GetAwaiter().GetResult();
        var currentSession = editorSession.PlaybackWorkflow.Session!;
        PumpUiQueue();
        var currentDuration = timeline.DurationSeconds;
        var currentTime = time.Text;
        var currentSpeed = speed.Text;
        Invoke(form, "RenderState", staleSnapshot);
        PumpUiQueue();

        Assert.AreSame(currentSession, editorSession.PlaybackWorkflow.Session);
        Assert.AreEqual(0d, timeline.PlayheadSeconds);
        Assert.AreEqual(currentDuration, timeline.DurationSeconds);
        Assert.AreEqual("Play", playPause.Text);
        Assert.AreEqual(currentTime, time.Text);
        Assert.AreEqual(currentSpeed, speed.Text);
    }

    [STATestMethod]
    public void HandySync_DropsQueuedNotificationsAfterSessionReplacement()
    {
        using var form = new HandyForm();
        using var staleSession = new MpvSession();
        using var currentSession = new MpvSession();
        _ = form.Handle;
        form.SessionController.Mpv = staleSession;
        form.SessionController.SetAttachmentObserved(true);

        var waveform = GetField<ScriptWaveformControl>(form, "_waveform");
        var status = (Label)GetField(form, "_status");
        var initialStatus = status.Text;

        form.SessionController.HandleMpvPositionChangedAsync(staleSession, 42d).GetAwaiter().GetResult();
        form.SessionController.OnMpvDurationChanged(staleSession, 120d);
        _ = form.SessionController.HandleMpvSpeedChangedAsync(staleSession);
        form.SessionController.OnMpvDisconnected(staleSession);
        // State commits before presentation; only work arriving after replacement is stale.
        initialStatus = status.Text;
        form.SessionController.Mpv = currentSession;
        _ = form.SessionController.HandleMpvSpeedChangedAsync(staleSession);
        PumpUiQueue();

        Assert.AreSame(currentSession, form.SessionController.Mpv);
        Assert.IsTrue(form.SessionController.State.Current.IsAttached);
        Assert.AreEqual(0d, GetField<double>(waveform, "_playheadSeconds"));
        Assert.AreEqual(0d, GetField<double>(waveform, "_mediaDurationSeconds"));
        Assert.AreEqual(initialStatus, status.Text);
    }

    private static object GetField(object target, string name)
    {
        var field = target.GetType().GetField(name, PrivateInstance);
        if (field is not null) return field.GetValue(target)!;
        return target.GetType().GetProperty(name, PrivateInstance)!.GetValue(target)!;
    }

    private static T GetField<T>(object target, string name) =>
        (T)GetField(target, name);

    private static void SetField(object target, string name, object? value)
    {
        var field = target.GetType().GetField(name, PrivateInstance);
        if (field is not null) { field.SetValue(target, value); return; }
        target.GetType().GetProperty(name, PrivateInstance)?.SetValue(target, value);
    }

    private static void Invoke(object target, string method, params object[] arguments) =>
        target.GetType().GetMethod(method, PrivateInstance)!.Invoke(target, arguments);

    private static void Observe(IEditorPlaybackAdapter adapter, string property, string value) =>
        typeof(MpvSession).GetMethod("HandleLine", PrivateInstance)!.Invoke(((MpvPlaybackAdapter)adapter).UnderlyingSession,
            new object[] { $"{{\"event\":\"property-change\",\"name\":\"{property}\",\"data\":{value}}}" });

    private static Task InvokeTask(object target, string method, params object[] arguments) =>
        (Task)target.GetType().GetMethod(method, PrivateInstance)!.Invoke(target, arguments)!;

    private static void PumpUiQueue()
    {
        Application.DoEvents();
        Application.DoEvents();
    }
}
