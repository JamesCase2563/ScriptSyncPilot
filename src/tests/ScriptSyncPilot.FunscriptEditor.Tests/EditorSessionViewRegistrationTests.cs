using System.Collections.Concurrent;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.FunscriptEditor;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class EditorSessionViewRegistrationTests
{
    [TestMethod]
    public void AdditionalHiddenViewsReuseSessionStateWithoutCreatingAnotherPlaybackOwner()
    {
        var documentCreations = 0;
        var historyCreations = 0;
        var playbackCreations = 0;
        var context = new QueuedSynchronizationContext();
        using var application = new EditorApplication(
            () => { documentCreations++; return new Funscript(); },
            () => { historyCreations++; return new ActionHistory(); },
            () => { playbackCreations++; return new MpvPlaybackAdapter(); },
            () => context);
        var session = application.CreateSession();
        Assert.ThrowsException<InvalidOperationException>(() => application.CreateSession(),
            "One application composition cannot create a second document/history owner.");
        Assert.IsFalse(session.Dispatch(new UnhandledEditorCommand()),
            "Unowned commands must be rejected instead of being routed through a form callback.");
        var first = new RecordingView();
        var second = new RecordingView();
        using var firstRegistration = session.RegisterView(first);
        using var secondRegistration = session.RegisterView(second);
        secondRegistration.SetVisible(false);

        session.PublishState(documentChanged: true);
        context.Drain();

        Assert.AreEqual(1, documentCreations);
        Assert.AreEqual(1, historyCreations);
        Assert.AreEqual(0, playbackCreations);
        Assert.AreEqual(1, first.States.Count, "The stale initial snapshot must be skipped.");
        Assert.AreEqual(0, second.States.Count, "A hidden view must not receive updates.");
        Assert.AreSame(first.States[0].Document, session.State.Document,
            "All views render the one session's immutable document payload.");

        secondRegistration.SetVisible(true);
        context.Drain();
        Assert.AreEqual(1, second.States.Count);
        Assert.AreSame(first.States[0].Document, second.States[0].Document);

        second.IsDisposed = true;
        session.PublishState();
        context.Drain();
        Assert.AreEqual(1, second.States.Count, "Disposed views must not receive later state callbacks.");
        Assert.AreEqual(0, playbackCreations, "Registering views must not create mpv sessions.");
    }

    [TestMethod]
    public void PlaybackCallbacksUseOwnerContextWhenEveryViewIsHidden()
    {
        var context = new QueuedSynchronizationContext();
        using var application = new EditorApplication(createViewContext: () => context);
        var session = application.CreateSession();
        var view = new RecordingView();
        using var registration = session.RegisterView(view);
        context.Drain();
        registration.SetVisible(false);
        var initialRenderCount = view.States.Count;
        var initialRevision = session.State.Revision;

        Task.Run(() => session.Dispatch(new StopPlaybackCommand(session.State.Playback.Generation)))
            .GetAwaiter().GetResult();

        Assert.AreEqual(initialRevision, session.State.Revision,
            "A worker-thread playback callback must wait for the session owner context even when no view is visible.");
        context.Drain();
        Assert.IsTrue(session.State.Revision > initialRevision);
        Assert.AreEqual(initialRenderCount, view.States.Count, "Hidden views must not receive the queued state update.");
    }

    private sealed class RecordingView : IEditorSessionView
    {
        public bool IsDisposed { get; set; }
        public List<EditorSessionState> States { get; } = [];
        public void RenderState(EditorSessionState state) => States.Add(state);
    }

    private sealed record UnhandledEditorCommand : EditorCommand;

    private sealed class QueuedSynchronizationContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback callback, object? state) => _queue.Enqueue((callback, state));

        public void Drain()
        {
            while (_queue.TryDequeue(out var item)) item.Callback(item.State);
        }
    }
}
