using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class EditorPlaybackWorkflowTests
{
    [TestMethod]
    public void LaunchUsesPausedOneXDefaultsAndOnlyTerminatesItsOwnedProcess() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        using var workflow = new EditorPlaybackWorkflow(static () => new MpvPlaybackAdapter(), host);
        var pipe = MpvTestPipe.CreatePipePath();

        await workflow.LaunchAsync("mpv-test.exe", "movie file.mkv", pipe);

        var process = host.Started.Single();
        CollectionAssert.AreEqual(new[]
        {
            $"--input-ipc-server={pipe}", "--pause", "--speed=1", "movie file.mkv"
        }, process.Arguments.ToArray());
        Assert.IsTrue(workflow.IsConnected);
        Assert.IsTrue(workflow.IsPaused);

        workflow.Detach();
        Assert.AreEqual(0, process.Terminations, "Detaching must leave an editor-launched player alive.");
        Assert.IsTrue(process.IsRunning);

        await workflow.AttachAsync(pipe);
        Assert.AreEqual(0, process.Terminations, "Reattaching to the owned pipe must preserve its process.");

        workflow.Shutdown();
        Assert.AreEqual(1, process.Terminations, "Shutdown must terminate the process launched by this workflow.");
        Assert.IsFalse(process.IsRunning);
        workflow.Shutdown();
        Assert.AreEqual(1, process.Terminations, "Repeated shutdown must not terminate the process more than once.");
    });

    [TestMethod]
    public void ExternalPlayerIsNeverTerminatedByDetachOrShutdown() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        using var workflow = new EditorPlaybackWorkflow(static () => new MpvPlaybackAdapter(), host);
        using var external = new MpvTestPipe();

        await workflow.AttachAsync(external.PipePath);
        workflow.Detach();
        await workflow.AttachAsync(external.PipePath);
        workflow.Shutdown();

        Assert.AreEqual(0, host.TerminationCount);
        Assert.AreEqual(0, host.Started.Count);
    });

    [TestMethod]
    public void ShutdownDuringAttachDoesNotReportStaleAttachmentFailure() => RunPlaybackWork(async () =>
    {
        var adapter = new BlockingPlaybackAdapter();
        using var workflow = new EditorPlaybackWorkflow(() => adapter, new RecordingPlaybackProcessHost());
        var failures = new ConcurrentQueue<string>();
        workflow.Failed += failures.Enqueue;

        var attach = workflow.AttachAsync(@"\\.\pipe\stale-attach");
        await adapter.AttachStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        workflow.Shutdown();
        adapter.Release.TrySetResult();
        await attach.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.AreEqual(0, failures.Count);
    });

    [TestMethod]
    public void ShutdownDuringLaunchPreventsThePendingAttachFromResurrectingPlayback() => RunPlaybackWork(async () =>
    {
        using var host = new BlockingPlaybackProcessHost();
        var createdAdapters = 0;
        using var workflow = new EditorPlaybackWorkflow(() =>
        {
            createdAdapters++;
            return new BlockingPlaybackAdapter();
        }, host);

        var launch = Task.Run(() => workflow.LaunchAsync("mpv-test.exe", "movie.mkv", "pipe"));
        await host.StartEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        workflow.Shutdown();
        host.ReleaseStart.TrySetResult();
        await launch.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.IsFalse(workflow.IsConnected);
        Assert.AreEqual(0, createdAdapters, "A launch invalidated by shutdown must not create or attach a player adapter.");
        Assert.IsTrue(host.Process.Terminated, "A process returned after shutdown must be terminated immediately.");
    });

    [TestMethod]
    public void ReplacingOwnedPlayerWithExternalPipeTerminatesOnlyTheOwnedProcess() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        using var workflow = new EditorPlaybackWorkflow(static () => new MpvPlaybackAdapter(), host);
        using var external = new MpvTestPipe();
        var ownedPipe = MpvTestPipe.CreatePipePath();

        await workflow.LaunchAsync("mpv-test.exe", "movie.mkv", ownedPipe);
        var ownedProcess = host.Started.Single();
        await workflow.AttachAsync(external.PipePath);

        Assert.AreEqual(1, ownedProcess.Terminations);
        Assert.IsTrue(workflow.IsConnected);
        workflow.Shutdown();
        Assert.AreEqual(1, ownedProcess.Terminations,
            "Shutting down after external attach must not terminate anything a second time.");
    });

    [TestMethod]
    public void ObservationsPublishAndCallbacksFromReplacedPlayerAreIgnored() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        var adapters = new List<IEditorPlaybackAdapter>();
        using var workflow = new EditorPlaybackWorkflow(() =>
        {
            var adapter = new MpvPlaybackAdapter();
            adapters.Add(adapter);
            return adapter;
        }, host);
        using var oldPipe = new MpvTestPipe();
        using var currentPipe = new MpvTestPipe();

        await workflow.AttachAsync(oldPipe.PipePath);
        var oldSession = adapters[^1];
        await oldPipe.SendPropertyAsync("time-pos", 12.5);
        await oldPipe.SendPropertyAsync("pause", false);
        await oldPipe.SendPropertyAsync("duration", 180.0);
        await oldPipe.SendPropertyAsync("speed", 1.5);
        await oldPipe.SendPropertyAsync("estimated-vf-fps", 29.97);
        await WaitUntilAsync(() => workflow.PositionSeconds == 12.5
            && !workflow.IsPaused && workflow.DurationSeconds == 180
            && workflow.Speed == 1.5 && workflow.FrameRate == 29.97);

        await workflow.AttachAsync(currentPipe.PipePath);
        var currentSession = adapters[^1];
        await currentPipe.SendPropertyAsync("time-pos", 42.0);
        await currentPipe.SendPropertyAsync("pause", false);
        await currentPipe.SendPropertyAsync("duration", 240.0);
        await currentPipe.SendPropertyAsync("speed", 2.0);
        await currentPipe.SendPropertyAsync("estimated-vf-fps", 24.0);
        await WaitUntilAsync(() => workflow.PositionSeconds == 42
            && !workflow.IsPaused && workflow.DurationSeconds == 240
            && workflow.Speed == 2 && workflow.FrameRate == 24);

        Observe(oldSession, "time-pos", "99");
        Observe(oldSession, "pause", "true");
        Observe(oldSession, "duration", "999");
        Observe(oldSession, "speed", "4");
        Observe(oldSession, "estimated-vf-fps", "60");

        Assert.AreSame(currentSession, adapters[^1]);
        Assert.AreEqual(currentPipe.PipePath, workflow.ActivePipe);
        Assert.AreEqual(42, workflow.PositionSeconds);
        Assert.IsFalse(workflow.IsPaused);
        Assert.AreEqual(240, workflow.DurationSeconds);
        Assert.AreEqual(2, workflow.Speed);
        Assert.AreEqual(24, workflow.FrameRate);
    });

    [TestMethod]
    public void DirectionAndQueuedKeyboardSpeedAreWrittenInOrder() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        using var workflow = new EditorPlaybackWorkflow(static () => new MpvPlaybackAdapter(), host);
        using var pipe = new MpvTestPipe();

        await workflow.AttachAsync(pipe.PipePath);
        await WaitUntilAsync(() => workflow.FrameRate == 30);
        workflow.Execute(new SetDirectionAndQueueSpeedCommand(false, 1.25m, workflow.Generation));

        var direction = await pipe.ReadUntilCommandAsync("play-direction");
        var speed = await pipe.ReadUntilCommandAsync("speed");
        AssertCommand(direction, "set_property", "play-direction", "backward");
        AssertCommand(speed, "set_property", "speed", 1.25);
    });

    [TestMethod]
    public void ReplacingPlayerAfterDirectionWritePreventsQueuedSpeedFromTargetingReplacement() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        var first = new ControlledDirectionPlaybackAdapter(blockDirection: true);
        var replacement = new ControlledDirectionPlaybackAdapter(blockDirection: false);
        var adapters = new Queue<IEditorPlaybackAdapter>([first, replacement]);
        using var workflow = new EditorPlaybackWorkflow(() => adapters.Dequeue(), host);

        await workflow.AttachAsync("first-player");
        var combined = workflow.SetDirectionAndQueueSpeedAsync(forward: false, speed: 1.25m,
            playbackGeneration: workflow.Generation);
        await first.DirectionStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await workflow.AttachAsync("replacement-player");
        first.ReleaseDirection.TrySetResult();
        await combined.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.AreEqual(0, replacement.SpeedWriteCount,
            "The speed continuation from a replaced player must not target the replacement adapter.");
        Assert.AreEqual(0, first.SpeedWriteCount,
            "A replacement invalidates the old combined command before its speed write.");
    });

    [TestMethod]
    public void ReplacingPlayerAfterKeypadDirectionPreventsOldSpeedFromTargetingReplacement() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        var first = new ControlledDirectionPlaybackAdapter(blockDirection: true);
        var replacement = new ControlledDirectionPlaybackAdapter(blockDirection: false);
        var adapters = new Queue<IEditorPlaybackAdapter>([first, replacement]);
        using var workflow = new EditorPlaybackWorkflow(() => adapters.Dequeue(), host);

        await workflow.AttachAsync("first-player");
        await workflow.HandleKeypadInputAsync(Keys.Subtract, workflow.Generation);
        var keypad = workflow.HandleKeypadInputAsync(Keys.NumPad2, workflow.Generation);
        await first.DirectionStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await workflow.AttachAsync("replacement-player");
        first.ReleaseDirection.TrySetResult();
        await keypad.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.AreEqual(0, replacement.SpeedWriteCount,
            "A keypad speed from a replaced player must not target the replacement adapter.");
        Assert.AreEqual(0, first.SpeedWriteCount,
            "A replacement invalidates the keypad command before its speed write.");
    });

    [TestMethod]
    public void FailedKeyboardSpeedWriteClearsPendingTargetBeforeNextAdjustment() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        var adapter = new ControlledDirectionPlaybackAdapter(blockDirection: false, failSpeedWrites: true);
        using var workflow = new EditorPlaybackWorkflow(() => adapter, host);
        using var pipe = new MpvTestPipe();
        var failures = new ConcurrentQueue<string>();
        var stateChanges = 0;
        workflow.Failed += failures.Enqueue;
        workflow.StateChanged += () => stateChanges++;

        await workflow.AttachAsync(pipe.PipePath);
        stateChanges = 0;
        await workflow.QueueKeyboardSpeedAsync(1.05m);

        Assert.IsNull(workflow.PendingKeyboardSpeed);
        Assert.AreEqual(1, failures.Count);
        Assert.IsTrue(stateChanges >= 2, "The pending target and its failure cleanup must both publish state.");

        await workflow.AdjustKeyboardSpeedAsync(-1);

        CollectionAssert.AreEqual(new[] { 1.05, 0.95 }, adapter.SpeedWrites.ToArray());
        Assert.IsNull(workflow.PendingKeyboardSpeed);
    });

    [TestMethod]
    public void AlreadyObservedSpeedDoesNotLeaveAStalePendingTarget() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        var adapter = new ControlledDirectionPlaybackAdapter(blockDirection: false);
        using var workflow = new EditorPlaybackWorkflow(() => adapter, host);
        await workflow.AttachAsync("speed-player");

        await workflow.SetSpeedAsync(1.0);

        Assert.IsNull(workflow.PendingKeyboardSpeed);
        Assert.AreEqual(0, adapter.SpeedWriteCount,
            "Setting the player to its already observed speed needs no write or acknowledgement event.");

        adapter.PublishSpeed(1.25);
        await workflow.AdjustKeyboardSpeedAsync(1);

        CollectionAssert.AreEqual(new[] { 1.30 }, adapter.SpeedWrites.ToArray(),
            "A later keyboard adjustment should use the new player observation as its baseline.");
    });

    [TestMethod]
    public void SpeedTargetQueuedDuringWriteIsDrainedBeforeTheQueueBecomesIdle() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        var adapter = new ControlledDirectionPlaybackAdapter(blockDirection: false, blockFirstSpeedWrite: true);
        using var workflow = new EditorPlaybackWorkflow(() => adapter, host);
        await workflow.AttachAsync("speed-player");

        var firstWrite = workflow.QueueKeyboardSpeedAsync(1.05m);
        await adapter.FirstSpeedWriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await workflow.QueueKeyboardSpeedAsync(1.10m);
        adapter.ReleaseFirstSpeedWrite.TrySetResult();
        await firstWrite.WaitAsync(TimeSpan.FromSeconds(3));

        CollectionAssert.AreEqual(new[] { 1.05, 1.10 }, adapter.SpeedWrites.ToArray());
        Assert.AreEqual(1.10m, workflow.PendingKeyboardSpeed,
            "The last successfully queued target remains available for the next relative adjustment.");
    });

    [TestMethod]
    public void NewerSeekIsEnqueuedAfterTheSeekThatPublishedItsState() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        var adapter = new ControlledDirectionPlaybackAdapter(blockDirection: false);
        using var workflow = new EditorPlaybackWorkflow(() => adapter, host);
        await workflow.AttachAsync("seek-player");

        Task? newerSeek = null;
        var startNewerSeek = true;
        workflow.StateChanged += () =>
        {
            if (!startNewerSeek) return;
            startNewerSeek = false;
            newerSeek = workflow.SeekAsync(2);
        };

        await workflow.SeekAsync(1);
        await newerSeek!;

        CollectionAssert.AreEqual(new[] { 1d, 2d }, adapter.SeekTargets,
            "A reentrant newer seek must enqueue after the current seek, never before it.");
    });

    [TestMethod]
    public void ConfirmedPausedStepIncrementsItsPublishedCompletionRevision() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        var adapter = new ControlledDirectionPlaybackAdapter(blockDirection: false);
        using var workflow = new EditorPlaybackWorkflow(() => adapter, host);

        await workflow.AttachAsync("paused-player");
        Assert.AreEqual(0L, workflow.StepCompletionRevision);

        await workflow.StepAsync(10, frameStep: false);
        await WaitUntilAsync(() => workflow.StepCompletionRevision == 1);

        Assert.AreEqual(1L, workflow.StepCompletionRevision);
    });

    [TestMethod]
    public void KeypadInputIsHandledByPlaybackWorkflowWithoutAFormCallback() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        using var workflow = new EditorPlaybackWorkflow(static () => new MpvPlaybackAdapter(), host);
        using var pipe = new MpvTestPipe();

        await workflow.AttachAsync(pipe.PipePath);
        await pipe.SendPropertyAsync("speed", 1.0);
        await WaitUntilAsync(() => workflow.Speed is not null);
        workflow.Execute(new KeypadInputCommand(Keys.Divide, workflow.Generation));
        await pipe.ReadUntilCommandAsync("play-direction");
        workflow.Execute(new KeypadInputCommand(Keys.Subtract, workflow.Generation));
        workflow.Execute(new KeypadInputCommand(Keys.NumPad2, workflow.Generation));

        var direction = await pipe.ReadUntilCommandAsync("play-direction");
        var speed = await pipe.ReadUntilCommandAsync("speed");
        AssertCommand(direction, "set_property", "play-direction", "backward");
        AssertCommand(speed, "set_property", "speed", 0.2);
        Assert.IsFalse(workflow.KeypadDirectionForward);
        Assert.IsFalse(workflow.KeypadWholeNumberMode);
    });

    [TestMethod]
    public void FailedKeypadDirectionWriteKeepsPreviousDirectionForFollowingSpeedInput() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        var adapter = new ControlledDirectionPlaybackAdapter(blockDirection: false, failNextDirectionWrite: true);
        using var workflow = new EditorPlaybackWorkflow(() => adapter, host);
        await workflow.AttachAsync("keypad-player");

        await Assert.ThrowsExceptionAsync<IOException>(() =>
            workflow.HandleKeypadInputAsync(Keys.Divide, workflow.Generation));

        Assert.IsTrue(workflow.KeypadDirectionForward,
            "A failed direction write must not publish backward mode.");
        await workflow.HandleKeypadInputAsync(Keys.NumPad2, workflow.Generation);

        CollectionAssert.AreEqual(new[] { false, true }, adapter.DirectionWrites.ToArray());
        CollectionAssert.AreEqual(new[] { 2d }, adapter.SpeedWrites.ToArray());
        Assert.IsTrue(workflow.KeypadDirectionForward);
    });

    [TestMethod]
    public void KeypadPlaybackInputsAreIgnoredAfterShutdown() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        using var workflow = new EditorPlaybackWorkflow(static () => new MpvPlaybackAdapter(), host);
        using var pipe = new MpvTestPipe();
        var failures = new ConcurrentQueue<string>();
        workflow.Failed += failures.Enqueue;

        await workflow.AttachAsync(pipe.PipePath);
        workflow.Shutdown();
        var generation = workflow.Generation;

        await workflow.HandleKeypadInputAsync(Keys.Divide, generation);
        await workflow.HandleKeypadInputAsync(Keys.NumPad2, generation);

        Assert.IsFalse(workflow.IsConnected);
        Assert.IsTrue(workflow.KeypadDirectionForward);
        Assert.IsNull(workflow.PendingKeyboardSpeed);
        Assert.AreEqual(0, failures.Count);
    });

    [TestMethod]
    public void ReplacementDuringPausedSeekQueryCancelsTheOldResultAndError() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        using var workflow = new EditorPlaybackWorkflow(static () => new MpvPlaybackAdapter(), host);
        using var oldPipe = new MpvTestPipe();
        using var currentPipe = new MpvTestPipe();
        var failures = new ConcurrentQueue<string>();
        workflow.Failed += failures.Enqueue;

        await workflow.AttachAsync(oldPipe.PipePath);
        oldPipe.HoldPositionQueries();
        await workflow.SeekAsync(10);
        await oldPipe.PositionQueryObserved.WaitAsync(TimeSpan.FromSeconds(3));

        await workflow.AttachAsync(currentPipe.PipePath);

        Assert.AreEqual(currentPipe.PipePath, workflow.ActivePipe);
        Assert.AreEqual(0, workflow.PositionSeconds);
        Assert.AreEqual(0, failures.Count, "A failed old-player query must not be reported after replacement.");
    });

    [TestMethod]
    public void DisconnectDuringPausedSeekQueryCleansUpOwnedPlayer() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        using var workflow = new EditorPlaybackWorkflow(static () => new MpvPlaybackAdapter(), host);
        var failures = new ConcurrentQueue<string>();
        workflow.Failed += failures.Enqueue;

        await workflow.LaunchAsync("mpv-test.exe", "movie.mkv", MpvTestPipe.CreatePipePath());
        var process = host.Started.Single();
        process.Pipe.HoldPositionQueries();
        await workflow.SeekAsync(8);
        await process.Pipe.PositionQueryObserved.WaitAsync(TimeSpan.FromSeconds(3));
        process.Pipe.Disconnect();

        await WaitUntilAsync(() => !workflow.IsConnected && process.Terminations == 1);

        Assert.IsFalse(workflow.IsConnected);
        Assert.AreEqual(1, process.Terminations);
        Assert.AreEqual(0, failures.Count, "Cleanup of the disconnected player must suppress its stale seek failure.");
    });

    [TestMethod]
    public void CurrentTransportFailuresAreReportedByPlaybackWorkflow() => RunPlaybackWork(async () =>
    {
        using var host = new RecordingPlaybackProcessHost();
        using var adapter = new MpvPlaybackAdapter();
        using var workflow = new EditorPlaybackWorkflow(() => adapter, host);
        using var pipe = new MpvTestPipe();
        var failures = new ConcurrentQueue<string>();
        workflow.Failed += failures.Enqueue;

        await workflow.AttachAsync(pipe.PipePath);
        adapter.Dispose();
        await workflow.SeekAsync(3);
        await WaitUntilAsync(() => failures.Count == 1);
        workflow.Execute(new TogglePlaybackCommand(workflow.Generation));
        await WaitUntilAsync(() => failures.Count == 2);

        CollectionAssert.AreEqual(new[]
        {
            "Seek failed: mpv IPC pipe is not connected.",
            "Playback command failed: mpv IPC pipe is not connected.",
        }, failures.ToArray());
    });

    [STATestMethod]
    public void TimelineFollowTracksPublishedPlayingPositionAndKeepsZoom()
    {
        using var pipe = new MpvTestPipe();
        using var form = new MainForm(new EditorSettings());
        form.ClientSize = new System.Drawing.Size(1100, 700);
        form.Show();
        System.Windows.Forms.Application.DoEvents();
        var editorSession = GetField<EditorSession>(form, "_session");
        var timeline = GetField<TimelineControl>(form, "_timeline");
        timeline.PixelsPerSecond = 100;
        Assert.IsTrue(editorSession.Dispatch(new AttachPlaybackCommand(pipe.PipePath,
            editorSession.State.Playback.Generation)));
        PumpUntil(() => editorSession.State.Playback.IsConnected);

        pipe.SendPropertyAsync("duration", 120.0).GetAwaiter().GetResult();
        pipe.SendPropertyAsync("pause", false).GetAwaiter().GetResult();
        pipe.SendPropertyAsync("time-pos", 5.0).GetAwaiter().GetResult();
        PumpUntil(() => timeline.PlayheadSeconds == 5);
        var startAtFive = GetField<HScrollBar>(timeline, "_scrollBar").Value;

        pipe.SendPropertyAsync("time-pos", 15.0).GetAwaiter().GetResult();
        PumpUntil(() => timeline.PlayheadSeconds == 15);

        Assert.IsTrue(GetField<HScrollBar>(timeline, "_scrollBar").Value > startAtFive,
            "Published playing positions should advance the timeline viewport at the active follow anchor.");
        Assert.AreEqual(100.0, timeline.PixelsPerSecond, "Follow must preserve the user's zoom.");
        Assert.AreEqual(15.0, timeline.PlayheadSeconds);
    }

    private static void AssertCommand(string line, string name, string property, object value)
    {
        using var document = JsonDocument.Parse(line);
        var command = document.RootElement.GetProperty("command");
        Assert.AreEqual(name, command[0].GetString());
        Assert.AreEqual(property, command[1].GetString());
        if (value is string text) Assert.AreEqual(text, command[2].GetString());
        else Assert.AreEqual(Convert.ToDouble(value), command[2].GetDouble());
    }

    private static void RunPlaybackWork(Func<Task> action) =>
        Task.Run(action).GetAwaiter().GetResult();

    private static void Observe(IEditorPlaybackAdapter adapter, string property, string value) =>
        typeof(MpvSession).GetMethod("HandleLine", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(typeof(MpvPlaybackAdapter).GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(adapter),
                [$"{{\"event\":\"property-change\",\"name\":\"{property}\",\"data\":{value}}}"]);

    private static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static void PumpUntil(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            System.Windows.Forms.Application.DoEvents();
            Thread.Sleep(5);
        }
        Assert.IsTrue(condition(), "The UI did not render the expected playback state before timeout.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(5, timeout.Token).ConfigureAwait(false);
    }

#pragma warning disable CS0067
    private sealed class BlockingPlaybackAdapter : IEditorPlaybackAdapter
    {
        public TaskCompletionSource AttachStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public event Action<double>? PositionChanged;
        public event Action<bool>? PauseChanged;
        public event Action<double>? DurationChanged;
        public event Action<double>? SpeedChanged;
        public event Action<double?>? FrameRateChanged;
        public event Action? Disconnected;

        public bool IsPaused => true;
        public double PositionSeconds => 0;
        public double DurationSeconds => 0;
        public double? Speed => 1;
        public double? FrameRate => 30;

        public async Task AttachAsync(string pipe, CancellationToken cancellationToken)
        {
            AttachStarted.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
        }

        public Task SeekAsync(double seconds, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<double> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult(0d);
        public Task<double?> GetFrameRateAsync(CancellationToken cancellationToken) => Task.FromResult<double?>(30);
        public Task SeekRelativeAsync(double deltaSeconds, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StepFrameAsync(bool forward, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SetPauseAsync(bool paused, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SetSpeedAsync(double speed, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SetPlayDirectionAsync(bool forward, CancellationToken cancellationToken) => Task.CompletedTask;
        public void Dispose() { }
    }
#pragma warning restore CS0067

#pragma warning disable CS0067
    private sealed class ControlledDirectionPlaybackAdapter(bool blockDirection, bool failSpeedWrites = false,
        bool failNextDirectionWrite = false, bool blockFirstSpeedWrite = false) : IEditorPlaybackAdapter
    {
        public TaskCompletionSource DirectionStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseDirection { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FirstSpeedWriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseFirstSpeedWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int SpeedWriteCount { get; private set; }
        public List<double> SpeedWrites { get; } = [];
        public List<double> SeekTargets { get; } = [];
        public List<bool> DirectionWrites { get; } = [];
        private bool _failNextDirectionWrite = failNextDirectionWrite;
        private double? _speed = 1;

        public event Action<double>? PositionChanged;
        public event Action<bool>? PauseChanged;
        public event Action<double>? DurationChanged;
        public event Action<double>? SpeedChanged;
        public event Action<double?>? FrameRateChanged;
        public event Action? Disconnected;

        public bool IsPaused => true;
        public double PositionSeconds => 0;
        public double DurationSeconds => 0;
        public double? Speed => _speed;
        public double? FrameRate => 30;

        public void PublishSpeed(double speed)
        {
            _speed = speed;
            SpeedChanged?.Invoke(speed);
        }

        public Task AttachAsync(string pipe, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SeekAsync(double seconds, CancellationToken cancellationToken)
        {
            SeekTargets.Add(seconds);
            return Task.CompletedTask;
        }
        public Task<double> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult(0d);
        public Task<double?> GetFrameRateAsync(CancellationToken cancellationToken) => Task.FromResult<double?>(30);
        public Task SeekRelativeAsync(double deltaSeconds, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StepFrameAsync(bool forward, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SetPauseAsync(bool paused, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task SetSpeedAsync(double speed, CancellationToken cancellationToken)
        {
            SpeedWriteCount++;
            SpeedWrites.Add(speed);
            if (failSpeedWrites) throw new IOException("controlled speed write failure");
            if (blockFirstSpeedWrite && SpeedWriteCount == 1)
            {
                FirstSpeedWriteStarted.TrySetResult();
                await ReleaseFirstSpeedWrite.Task;
            }
        }

        public async Task SetPlayDirectionAsync(bool forward, CancellationToken cancellationToken)
        {
            DirectionWrites.Add(forward);
            DirectionStarted.TrySetResult();
            if (blockDirection) await ReleaseDirection.Task;
            if (_failNextDirectionWrite)
            {
                _failNextDirectionWrite = false;
                throw new IOException("controlled direction write failure");
            }
        }

        public void Dispose() { }
    }
#pragma warning restore CS0067

    private sealed class RecordingPlaybackProcessHost : IPlaybackProcessHost, IDisposable
    {
        public sealed class StartedProcess(string executable, IReadOnlyList<string> arguments, MpvTestPipe pipe)
        {
            public string Executable { get; } = executable;
            public IReadOnlyList<string> Arguments { get; } = arguments;
            public MpvTestPipe Pipe { get; } = pipe;
            public bool IsRunning { get; set; } = true;
            public int Terminations { get; set; }
        }

        private readonly List<MpvTestPipe> _pipes = [];
        public List<StartedProcess> Started { get; } = [];
        public int TerminationCount => Started.Sum(process => process.Terminations);

        public object Start(string executable, IReadOnlyList<string> arguments)
        {
            var pipeArgument = arguments.Single(argument => argument.StartsWith("--input-ipc-server=", StringComparison.Ordinal));
            var pipe = new MpvTestPipe(pipeArgument["--input-ipc-server=".Length..]);
            _pipes.Add(pipe);
            var process = new StartedProcess(executable, arguments.ToArray(), pipe);
            Started.Add(process);
            return process;
        }

        public bool IsRunning(object process) => process is StartedProcess { IsRunning: true };

        public void Terminate(object process)
        {
            if (process is not StartedProcess started || !started.IsRunning) return;
            started.Terminations++;
            started.IsRunning = false;
        }

        public void Dispose()
        {
            foreach (var pipe in _pipes) pipe.Dispose();
        }
    }

    private sealed class BlockingPlaybackProcessHost : IPlaybackProcessHost, IDisposable
    {
        public sealed class StartedProcess
        {
            public bool Terminated { get; set; }
        }

        public TaskCompletionSource StartEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseStart { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public StartedProcess Process { get; } = new();

        public object Start(string executable, IReadOnlyList<string> arguments)
        {
            StartEntered.TrySetResult();
            ReleaseStart.Task.GetAwaiter().GetResult();
            return Process;
        }

        public bool IsRunning(object process) => process is StartedProcess { Terminated: false };

        public void Terminate(object process)
        {
            if (process is StartedProcess started) started.Terminated = true;
        }

        public void Dispose() { }
    }

}
