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

    [STATestMethod]
    public void Editor_UsesGenerationToRejectSupersededPausedSeekResults()
    {
        using var pipe = new MpvTestPipe();
        using var form = new EditorForm(new EditorSettings());
        var editorSession = GetField<EditorSession>(form, "_session");
        var timeline = (TimelineControl)GetField(form, "_timeline");
        _ = form.Handle;
        AttachAndWait(editorSession, pipe.PipePath);
        pipe.HoldPositionQueries();
        var supersededQueryTask = pipe.WaitForNextPositionQueryAsync();
        Assert.IsTrue(editorSession.Dispatch(new SeekPlaybackCommand(2.0, editorSession.State.Playback.Generation)));
        var supersededQuery = supersededQueryTask.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        var currentQueryTask = pipe.WaitForNextPositionQueryAsync();
        Assert.IsTrue(editorSession.Dispatch(new SeekPlaybackCommand(3.0, editorSession.State.Playback.Generation)));
        PumpUntil(() => timeline.PlayheadSeconds == 3.0);
        supersededQuery.Complete(2.0);
        supersededQuery.ResponseWritten.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        var currentQuery = currentQueryTask.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        PumpUiQueue();

        Assert.AreEqual(3.0, editorSession.State.Playback.PositionSeconds,
            "Processing the superseded query's stale 2-second response must not replace the newer seek position.");
        Assert.AreEqual(3.0, timeline.PlayheadSeconds);

        currentQuery.Complete(3.0);
        currentQuery.ResponseWritten.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        PumpUntil(() => timeline.PlayheadSeconds == 3.0);
    }

    [STATestMethod]
    public void Editor_KeepsPausedNavigationCursorWhenMpvHasNotConfirmedSeek()
    {
        using var pipe = new MpvTestPipe();
        using var form = new EditorForm(new EditorSettings());
        var timeline = (TimelineControl)GetField(form, "_timeline");
        var editorSession = GetField<EditorSession>(form, "_session");
        _ = form.Handle;
        AttachAndWait(editorSession, pipe.PipePath);
        pipe.HoldPositionQueries();
        Assert.IsTrue(editorSession.Dispatch(new SeekPlaybackCommand(3.0, editorSession.State.Playback.Generation)));
        pipe.PositionQueryObserved.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        PumpUntil(() => timeline.PlayheadSeconds == 3.0);
        Assert.AreEqual(3.0, timeline.PlayheadSeconds,
            "An unconfirmed mpv position must not roll the paused navigation cursor back.");
    }

    [STATestMethod]
    public void Editor_DropsQueuedNotificationsAfterSessionReplacement()
    {
        using var stalePipe = new MpvTestPipe();
        using var currentPipe = new MpvTestPipe();
        using var form = new EditorForm(new EditorSettings());
        _ = form.Handle;
        var editorSession = GetField<EditorSession>(form, "_session");
        AttachAndWait(editorSession, stalePipe.PipePath);
        SendPropertyAndPump(stalePipe, "time-pos", 42.0);
        SendPropertyAndPump(stalePipe, "pause", false);
        SendPropertyAndPump(stalePipe, "duration", 120.0);
        SendPropertyAndPump(stalePipe, "speed", 1.5);
        PumpUntil(() => editorSession.State.Playback.PositionSeconds == 42
            && editorSession.State.Playback.DurationSeconds == 120 && editorSession.State.Playback.Speed == 1.5);
        var staleSnapshot = editorSession.State;

        var timeline = (TimelineControl)GetField(form, "_timeline");
        var playPause = (Button)GetField(form, "_playPauseButton");
        var time = (Label)GetField(form, "_timeLabel");
        var speed = (Label)GetField(form, "_speedLabel");
        AttachAndWait(editorSession, currentPipe.PipePath);
        PumpUiQueue();
        var currentDuration = timeline.DurationSeconds;
        var currentTime = time.Text;
        var currentSpeed = speed.Text;
        Invoke(form, "RenderState", staleSnapshot);
        PumpUiQueue();

        Assert.AreEqual(currentPipe.PipePath, editorSession.State.Playback.Endpoint);
        Assert.IsTrue(editorSession.State.Playback.Generation > staleSnapshot.Playback.Generation);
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

    private static void Invoke(object target, string method, params object[] arguments) =>
        target.GetType().GetMethod(method, PrivateInstance)!.Invoke(target, arguments);

    private static void AttachAndWait(EditorSession session, string pipe)
    {
        Assert.IsTrue(session.Dispatch(new AttachPlaybackCommand(pipe, session.State.Playback.Generation)));
        PumpUntil(() => session.State.Playback.IsConnected && session.State.Playback.Endpoint == pipe);
    }

    private static void PumpUntil(Func<bool> condition)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        Assert.IsTrue(condition(), "The UI did not render the expected playback state before timeout.");
    }

    private static void PumpUiQueue()
    {
        Application.DoEvents();
        Application.DoEvents();
    }

    private static void SendPropertyAndPump(MpvTestPipe pipe, string property, object value)
    {
        var send = pipe.SendPropertyAsync(property, value);
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!send.IsCompleted && timeout.Elapsed < TimeSpan.FromSeconds(5))
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        send.GetAwaiter().GetResult();
    }
}
