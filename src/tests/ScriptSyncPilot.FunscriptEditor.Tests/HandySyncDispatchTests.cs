using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncDispatchTests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PlaybackSnapshotsCommitBeforeDeliveryAndRejectReplacedPlayerObservations(bool replacePlayer)
    {
        var context = new QueuedContext();
        using var dispatcher = new HandySyncSessionDispatcher(context, deliveryThreadId: 0);
        using var controller = CreateController(dispatcher);
        using var original = new MpvSession();
        using var replacement = new MpvSession();
        var view = new RecordingView();
        controller.AttachView(view);
        controller.Mpv = original;
        controller.SetAttachmentObserved(true);
        controller.HandleMpvPositionChangedAsync(original, 42).GetAwaiter().GetResult();
        controller.OnMpvDurationChanged(original, 120);
        Assert.AreEqual(42d, controller.State.Current.PlaybackPositionSeconds);
        Assert.AreEqual(120d, controller.State.Current.PlaybackDurationSeconds);
        Assert.AreEqual(0, view.States.Count);
        if (replacePlayer)
        {
            controller.Mpv = replacement;
            var revision = controller.State.Current.Revision;
            controller.HandleMpvPositionChangedAsync(original, 99).GetAwaiter().GetResult();
            controller.OnMpvDurationChanged(original, 240);
            controller.OnMpvDisconnected(original);
            Assert.AreEqual(revision, controller.State.Current.Revision);
        }
        context.Drain();
        Assert.AreSame(replacePlayer ? replacement : original, controller.Mpv);
        Assert.AreEqual(replacePlayer ? 0d : 42d, view.States[^1].PlaybackPositionSeconds);
        Assert.AreEqual(replacePlayer ? 0d : 120d, view.States[^1].PlaybackDurationSeconds);
        Assert.AreEqual(controller.State.Current, view.States[^1]);
        AssertIncreasing(view.States);
    }

    [TestMethod]
    public async Task WorkerCommitsCompleteWithoutPumpingAndSnapshotsArriveInRevisionOrder()
    {
        var context = new QueuedContext();
        using var dispatcher = new HandySyncSessionDispatcher(context, deliveryThreadId: 0);
        using var controller = CreateController(dispatcher);
        var view = new RecordingView();
        controller.AttachView(view);
        await Task.Run(() => { controller.SetStatus("Worker commit"); controller.AcceptOffset(230); });

        Assert.AreEqual("Worker commit", controller.State.Current.Status);
        Assert.AreEqual(230, controller.State.Current.OffsetMilliseconds);
        Assert.AreEqual(0, view.States.Count, "State commits cannot wait for the application context.");
        Assert.AreEqual(1, context.PendingCount, "One drain preserves the ordered notification queue.");
        var deliveryThread = Environment.CurrentManagedThreadId;
        context.Drain();
        Assert.AreEqual(3, view.States.Count);
        AssertIncreasing(view.States);
        Assert.AreEqual(controller.State.Current, view.States[^1]);
        Assert.IsTrue(view.Threads.All(thread => thread == deliveryThread));
    }

    [TestMethod]
    public void EqualSnapshotsDoNotAdvanceRevisionOrNotifyAgain()
    {
        using var dispatcher = new HandySyncSessionDispatcher();
        using var controller = CreateController(dispatcher);
        var view = new RecordingView();
        controller.AttachView(view);
        controller.SetStatus("Stable");
        var state = controller.State.Current;
        controller.PublishViewState();
        controller.State.Publish(state with { Revision = 9999 });
        Assert.AreEqual(state.Revision, controller.State.Current.Revision);
        Assert.AreEqual(2, view.States.Count);
    }

    [TestMethod]
    public void ConcurrentSelectionsPublishCoherentScriptFactsAndStrictlyIncreasingRevisions()
    {
        var context = new QueuedContext();
        using var dispatcher = new HandySyncSessionDispatcher(context, deliveryThreadId: 0);
        using var controller = CreateController(dispatcher);
        var view = new RecordingView();
        controller.AttachView(view);
        Parallel.For(0, 100, index => controller.SelectScript(new Funscript(), $"script-{index}.funscript"));
        Assert.AreEqual(100L, controller.State.Current.ScriptVersion);
        context.Drain();

        Assert.AreEqual(101, view.States.Count);
        AssertIncreasing(view.States);
        CollectionAssert.AreEqual(Enumerable.Range(1, 100).Select(value => (long)value).ToArray(),
            view.States.Skip(1).Select(state => state.ScriptVersion).ToArray());
        Assert.AreEqual(100, view.States.Skip(1).Select(state => state.ScriptPath).Distinct().Count());
        Assert.IsTrue(view.States.Skip(1).All(state => state.HasScript && !state.IsReady));
    }

    [TestMethod]
    public void DetachAndReattachInvalidateOldRegistrationSnapshots()
    {
        var context = new QueuedContext();
        using var dispatcher = new HandySyncSessionDispatcher(context, deliveryThreadId: 0);
        using var controller = CreateController(dispatcher);
        var view = new RecordingView();
        controller.AttachView(view);
        controller.SetStatus("Before reattach");
        controller.DetachView(view);
        controller.AttachView(view);
        controller.SetStatus("After reattach");
        context.Drain();

        CollectionAssert.AreEqual(new[] { "Before reattach", "After reattach" }, view.States.Select(state => state.Status).ToArray());
        AssertIncreasing(view.States);
        controller.DetachView(view);
        controller.SetStatus("Detached");
        context.Drain();
        Assert.AreEqual(2, view.States.Count);
    }

    [TestMethod]
    public void ReentrantObserverCannotDeliverANewerSnapshotBeforeOtherViewsReceiveTheCurrentOne()
    {
        using var dispatcher = new HandySyncSessionDispatcher();
        using var controller = CreateController(dispatcher);
        var first = new RecordingView(state => { if (state.Status == "First") controller.SetStatus("Second"); });
        var second = new RecordingView();
        controller.AttachView(first);
        controller.AttachView(second);
        controller.SetStatus("First");

        CollectionAssert.AreEqual(new[] { "Idle", "First", "Second" }, second.States.Select(state => state.Status).ToArray());
        AssertIncreasing(first.States);
        AssertIncreasing(second.States);
    }

    [TestMethod]
    public void DisposeInvalidatesQueuedDeliveriesAndCleanupDoesNotNeedTheContextToRun()
    {
        var context = new QueuedContext();
        using var dispatcher = new HandySyncSessionDispatcher(context, deliveryThreadId: 0);
        var controller = CreateController(dispatcher);
        var view = new RecordingView();
        controller.AttachView(view);
        controller.SetStatus("Pending");
        controller.Dispose();
        Assert.IsTrue(controller.DisposalCompleted.IsCompletedSuccessfully, "Disposal must not wait for notification delivery.");
        dispatcher.Dispose();
        controller.SetStatus("Late cleanup commit");
        Assert.AreEqual("Late cleanup commit", controller.State.Current.Status);
        Assert.IsTrue(controller.State.Current.IsClosing);
        context.Drain();
        Assert.AreEqual(0, view.States.Count);
    }

    [TestMethod]
    public void EndedDeliveryContextCannotPreventStateCommitOrDisposal()
    {
        using var dispatcher = new HandySyncSessionDispatcher(new EndedContext(), deliveryThreadId: 0);
        using var controller = CreateController(dispatcher);
        controller.AttachView(new RecordingView());
        controller.AcceptStroke(20, 80);
        Assert.AreEqual(20, controller.State.Current.StrokeMinimumPercent);
        controller.Dispose();
        Assert.IsTrue(controller.DisposalCompleted.IsCompletedSuccessfully);
    }

    [STATestMethod]
    public void WorkerStatusCommitAndDeliveryDoNotRequireTheMainFormHandle()
    {
        using var form = new ScriptSyncPilot.HandySync.MainForm(new AppSettings(),
            _ => throw new AssertFailedException("No device expected."), _ => { });
        Assert.IsFalse(form.IsHandleCreated);
        Task.Run(() => form.SessionController.SetStatus("No form handle")).GetAwaiter().GetResult();
        Assert.AreEqual("No form handle", form.SessionController.State.Current.Status);
        Assert.IsFalse(form.IsHandleCreated);
        Application.DoEvents();
        var status = (Label)form.GetType().GetField("_status", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
        Assert.AreEqual("No form handle", status.Text);
        Assert.IsFalse(form.IsHandleCreated);
    }

    [STATestMethod]
    public void BothRenderersRejectAnOlderSnapshotAfterANewerOneHasRendered()
    {
        using var form = new ScriptSyncPilot.HandySync.MainForm(new AppSettings(),
            _ => throw new AssertFailedException("No device expected."), _ => { });
        using var minimal = new MinimalForm(form, form.SessionController);
        form.SessionController.AcceptOffset(140);
        var older = form.SessionController.State.Current;
        form.SessionController.AcceptOffset(240);
        ((IHandySyncSessionView)form).OnSessionStateChanged(older);
        ((IHandySyncSessionView)minimal).OnSessionStateChanged(older);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var fullOffset = (DeviceSliderControl)form.GetType().GetField("_offsetSlider", flags)!.GetValue(form)!;
        var minimalOffset = (DeviceSliderControl)minimal.GetType().GetField("_offset", flags)!.GetValue(minimal)!;
        Assert.AreEqual(240, fullOffset.LowerValue);
        Assert.AreEqual(240, minimalOffset.LowerValue);
    }

    [TestMethod]
    public async Task DisconnectCommitsFailureStatusAndReleasesClientWithoutPumpingDelivery()
    {
        var context = new QueuedContext();
        using var dispatcher = new HandySyncSessionDispatcher(context, deliveryThreadId: 0);
        using var controller = CreateController(dispatcher);
        using var client = new HandyApiClient("synthetic-key");
        controller.ReplaceHandyClient(client);
        controller.SetControlAvailability(false, false);
        Assert.IsTrue(controller.RetainDisconnectFailureStatus(client, controller.HandyGeneration, "Handy error; see log"));
        var host = new DisconnectHost();
        var view = new RecordingView();
        controller.AttachView(view);

        Assert.IsTrue(await Task.Run(() => controller.DisconnectDeviceAsync(host, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1))));
        Assert.IsNull(controller.Handy);
        Assert.IsFalse(controller.HandyDisconnecting);
        Assert.AreEqual(1, controller.DeviceCommandGate.CurrentCount);
        Assert.AreEqual("Handy error; see log", controller.State.Current.Status);
        Assert.IsNull(controller.DisconnectCompletionStatus);
        Assert.IsTrue(controller.State.Current.CanConnect && controller.State.Current.CanEditOffset);
        Assert.AreEqual(0, view.States.Count);
        context.Drain();
        Assert.AreEqual(controller.State.Current, view.States[^1]);
    }

    [TestMethod]
    public async Task QueuedDisconnectSnapshotsCannotOverwriteAReplacementConnection()
    {
        var context = new QueuedContext();
        using var dispatcher = new HandySyncSessionDispatcher(context, deliveryThreadId: 0);
        using var controller = CreateController(dispatcher);
        using var first = new HandyApiClient("synthetic-first");
        using var replacement = new HandyApiClient("synthetic-replacement");
        var host = new DisconnectHost();
        var view = new RecordingView();
        controller.AttachView(view);
        controller.ReplaceHandyClient(first);
        await Task.Run(() => controller.DisconnectDeviceAsync(host, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)));
        controller.ReplaceHandyClient(replacement);
        controller.SetStatus("Replacement connection");
        context.Drain();
        Assert.AreSame(replacement, controller.Handy);
        Assert.AreEqual("Replacement connection", controller.State.Current.Status);
        Assert.AreEqual(controller.State.Current, view.States[^1]);
        AssertIncreasing(view.States);
    }

    private static HandySyncSessionController CreateController(IHandySyncSessionDispatcher dispatcher) =>
        new(new Host(), new HandySyncSessionState(), _ => throw new AssertFailedException("No Handy client expected."), dispatcher);

    private static void AssertIncreasing(IReadOnlyList<HandySyncSessionViewState> states) =>
        Assert.IsTrue(states.Zip(states.Skip(1)).All(pair => pair.First.Revision < pair.Second.Revision));

    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _pending = new();
        public int PendingCount => _pending.Count;
        public override void Post(SendOrPostCallback callback, object? state) => _pending.Enqueue((callback, state));
        public void Drain() { while (_pending.TryDequeue(out var item)) item.Callback(item.State); }
    }

    private sealed class EndedContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) =>
            throw new System.ComponentModel.InvalidAsynchronousStateException("Synthetic ended message loop.");
    }

    private sealed class RecordingView(Action<HandySyncSessionViewState>? onState = null) : IHandySyncSessionView
    {
        public List<HandySyncSessionViewState> States { get; } = [];
        public List<int> Threads { get; } = [];
        public void OnSessionStateChanged(HandySyncSessionViewState state)
        {
            States.Add(state);
            Threads.Add(Environment.CurrentManagedThreadId);
            onState?.Invoke(state);
        }
        public void OnSessionLogMessage(string message) { }
    }

    private sealed class DisconnectHost : IHandyDisconnectHost
    {
        public void ReportDisconnectFailure(Exception error) => Assert.Fail(error.Message);
    }

    private sealed class Host : IHandySyncSessionHost
    {
        public AppSettings Settings { get; } = new();
        public void Log(string message) { }
    }
}
