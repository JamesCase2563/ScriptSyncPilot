using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.HandySync;
using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncSessionBoundaryTests
{
    [TestMethod]
    public void StatePublisherNotifiesAttachedViewAndDeduplicatesEqualState()
    {
        using var controller = CreateController();
        var view = new TestView();
        controller.AttachView(view);
        controller.State.Publish(new HandySyncSessionViewState(true, false, false, false, "Attached"));
        controller.State.Publish(new HandySyncSessionViewState(true, false, false, false, "Attached"));

        Assert.AreEqual(2, view.States.Count);
        Assert.IsTrue(view.States[1].IsAttached);
    }

    [TestMethod]
    public void DetachedViewReceivesNoLaterStateChanges()
    {
        using var controller = CreateController();
        var view = new TestView();
        controller.AttachView(view);
        controller.DetachView(view);
        controller.State.Publish(new HandySyncSessionViewState(false, true, true, false, "Playing"));

        Assert.AreEqual(1, view.States.Count);
    }

    private static HandySyncSessionController CreateController() => new(
        new TestHost(), new HandySyncSessionState(),
        () => Task.CompletedTask, () => Task.CompletedTask,
        () => Task.FromResult(false), () => Task.CompletedTask,
        _ => Task.CompletedTask, _ => { }, (_, _) => { });

    private sealed class TestView : IHandySyncSessionView
    {
        public List<HandySyncSessionViewState> States { get; } = [];
        public void OnSessionStateChanged(HandySyncSessionViewState state) => States.Add(state);
        public void OnSessionLogMessage(string message) { }
    }

    private sealed class TestHost : IHandySyncSessionHost
    {
        public AppSettings Settings { get; } = new();
        public Funscript? Script => null;
        public bool IsClosing => false;
        public CancellationToken LifetimeCancellation => CancellationToken.None;
        public void Post(Action callback) => callback();
        public void SetStatus(string text) { }
        public void Log(string message) { }
        public void SetOffsetState(string text) { }
        public void SetStrokeState(string text) { }
        public void SetPlaybackControls(bool attached, bool canPlay, bool canPause) { }
        public void ApplyAcceptedOffset(int milliseconds) { }
        public void ApplyAcceptedStrokeRange(HandyApiClient.SliderStroke stroke) { }
    }
}
