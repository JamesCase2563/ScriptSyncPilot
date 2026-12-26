using System.Diagnostics;
using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.FunscriptEditor;

/// <summary>Owns the playback connection, command lifetime, and any player process launched by this editor.</summary>
internal sealed class EditorPlaybackWorkflow : IDisposable
{
    private const double SeekPositionToleranceSeconds = 0.0005;
    private const int PendingSeekVerificationDelayMs = 200;
    private const int PendingSeekVerificationTimeoutMs = 2500;
    private const int PendingSeekQueryTimeoutMs = 500;
    private const int PendingSeekRetryDelayMs = 150;
    private readonly Func<MpvSession> _createSession;
    private readonly IPlaybackProcessHost _processHost;
    private readonly SemaphoreSlim _transitionGate = new(1, 1);
    private CancellationTokenSource _lifetime = new();
    private MpvSession? _session;
    private string? _activePipe;
    private string? _ownedPipe;
    private object? _ownedProcess;
    private long _generation;
    private long _seekGeneration;
    private PendingSeek? _pendingSeek;
    private decimal? _pendingKeyboardSpeed;
    private MpvSession? _pendingKeyboardSpeedSession;
    private bool _keyboardSpeedWriteActive;
    private long _keyboardSpeedGeneration;
    private bool _disposed;

    public EditorPlaybackWorkflow(Func<MpvSession> createSession, IPlaybackProcessHost processHost)
    {
        _createSession = createSession ?? throw new ArgumentNullException(nameof(createSession));
        _processHost = processHost ?? throw new ArgumentNullException(nameof(processHost));
    }

    public event Action<MpvSession>? Attached;
    public event Action<MpvSession>? Detached;
    public event Action<MpvSession>? Disconnected;
    public event Action<string>? Failed;
    public event Action? StateChanged;
    public event Action<MpvSession, double>? PositionConfirmed;
    public MpvSession? Session => _session;
    public string? ActivePipe => _activePipe;
    public long Generation => _generation;
    public CancellationToken LifetimeToken => _lifetime.Token;
    public decimal? PendingKeyboardSpeed => _pendingKeyboardSpeed;

    public void AdoptSessionForCompatibility(MpvSession? session)
    {
        ShutdownCore(terminateOwned: false);
        _lifetime = new CancellationTokenSource();
        _session = session;
        if (session is not null) Attached?.Invoke(session);
        StateChanged?.Invoke();
    }

    public async Task LaunchAsync(string executable, string videoPath, string pipe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentException.ThrowIfNullOrWhiteSpace(videoPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(pipe);
        await _transitionGate.WaitAsync();
        try
        {
            ShutdownCore(terminateOwned: true);
            try
            {
                _ownedProcess = _processHost.Start(executable,
                    [$"--input-ipc-server={pipe}", "--pause", "--speed=1", videoPath]);
                _ownedPipe = pipe;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
            {
                Failed?.Invoke($"Failed to launch mpv ('{executable}'): {ex.Message}");
                return;
            }

            await AttachCoreAsync(pipe);
        }
        finally { _transitionGate.Release(); }
    }

    public async Task AttachAsync(string pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        await _transitionGate.WaitAsync();
        try
        {
            var preserveOwned = _ownedProcess is not null && _processHost.IsRunning(_ownedProcess)
                && string.Equals(pipe, _ownedPipe, StringComparison.OrdinalIgnoreCase);
            ShutdownCore(terminateOwned: !preserveOwned);
            await AttachCoreAsync(pipe);
        }
        finally { _transitionGate.Release(); }
    }

    public void Detach() => ShutdownCore(terminateOwned: false);

    public void Shutdown() => ShutdownCore(terminateOwned: true);

    private async Task AttachCoreAsync(string pipe)
    {
        var lifetime = new CancellationTokenSource();
        _lifetime = lifetime;
        var session = _createSession();
        var generation = ++_generation;
        session.Disconnected += () =>
        {
            if (IsCurrent(session, generation)) Disconnected?.Invoke(session);
        };
        try
        {
            await session.AttachAsync(pipe, lifetime.Token);
            if (!IsCurrent(session, generation) || lifetime.IsCancellationRequested)
            {
                session.Dispose();
                return;
            }
            _session = session;
            _activePipe = pipe;
            Attached?.Invoke(session);
            StateChanged?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or ArgumentException)
        {
            Failed?.Invoke($"Could not attach to '{pipe}': {ex.Message}");
            session.Dispose();
            if (ReferenceEquals(_lifetime, lifetime)) ShutdownCore(terminateOwned: true);
        }
    }

    private bool IsCurrent(MpvSession session, long generation) =>
        !_disposed && generation == _generation && (_session is null || ReferenceEquals(_session, session));

    private void ShutdownCore(bool terminateOwned)
    {
        // Invalidate callbacks and cancel outstanding operations before disposing IPC or its process.
        _generation++;
        _seekGeneration++;
        _pendingSeek = null;
        ClearKeyboardSpeed();
        var previous = _session;
        _session = null;
        _activePipe = null;
        try { _lifetime.Cancel(); } catch (ObjectDisposedException) { }
        _lifetime.Dispose();
        previous?.Dispose();
        if (previous is not null) Detached?.Invoke(previous);
        if (terminateOwned && _ownedProcess is { } process)
        {
            try { _processHost.Terminate(process); }
            catch (Exception ex) { Failed?.Invoke($"Could not stop owned mpv: {ex.Message}"); }
            _ownedProcess = null;
            _ownedPipe = null;
        }
        StateChanged?.Invoke();
    }

    public bool ShouldApplyPosition(MpvSession session)
    {
        if (_pendingSeek is not { } pending || !ReferenceEquals(pending.Session, session)) return true;
        if (!session.IsPaused) { _pendingSeek = null; return true; }
        return false;
    }

    private async Task VerifyPausedSeekAsync(PendingSeek pending)
    {
        try
        {
            var token = _lifetime.Token;
            await Task.Delay(PendingSeekVerificationDelayMs, token);
            var deadline = Environment.TickCount64 + PendingSeekVerificationTimeoutMs;
            var retried = false;
            double? last = null;
            while (IsCurrent(pending) && pending.Session.IsPaused)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(PendingSeekQueryTimeoutMs);
                    var actual = await pending.Session.GetPositionAsync(timeout.Token);
                    if (!IsCurrent(pending) || !pending.Session.IsPaused) return;
                    last = actual;
                    if (IsPositionNearSeekTarget(pending.TargetSeconds, actual, pending.Session.FrameRate))
                    {
                        _pendingSeek = null;
                        PositionConfirmed?.Invoke(pending.Session, actual);
                        return;
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (OperationCanceledException) { }
                if (!IsCurrent(pending) || !pending.Session.IsPaused) return;
                if (!retried)
                {
                    await pending.Session.SeekAsync(pending.TargetSeconds, token);
                    retried = true;
                }
                if (Environment.TickCount64 >= deadline)
                {
                    Failed?.Invoke(last is { } actual
                        ? $"mpv did not confirm the requested point at {pending.TargetSeconds:0.000} s (last reported {actual:0.000} s); resuming position updates."
                        : "Could not verify the paused mpv seek; resuming position updates.");
                    _pendingSeek = null;
                    return;
                }
                await Task.Delay(PendingSeekRetryDelayMs, token);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (IsCurrent(pending))
            {
                Failed?.Invoke($"Could not verify the paused mpv seek: {ex.Message}");
                _pendingSeek = null;
            }
        }
    }

    private async Task AlignPausedStepAsync(MpvSession session, long generation)
    {
        try
        {
            var token = _lifetime.Token;
            await Task.Delay(PendingSeekVerificationDelayMs, token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(PendingSeekQueryTimeoutMs);
            var actual = await session.GetPositionAsync(timeout.Token);
            if (!token.IsCancellationRequested && generation == _seekGeneration
                && ReferenceEquals(_session, session) && session.IsPaused)
                PositionConfirmed?.Invoke(session, actual);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (generation == _seekGeneration && ReferenceEquals(_session, session))
                Failed?.Invoke($"Could not update the paused seek position: {ex.Message}");
        }
    }

    internal PendingSeek? BeginSeek(MpvSession session, double targetSeconds)
    {
        var generation = ++_seekGeneration;
        var pending = session.IsPaused ? new PendingSeek(session, targetSeconds, generation) : null;
        _pendingSeek = pending;
        return pending;
    }

    internal bool IsCurrent(PendingSeek pending) => ReferenceEquals(_pendingSeek, pending)
        && pending.Generation == _seekGeneration && ReferenceEquals(_session, pending.Session);

    internal static bool IsPositionNearSeekTarget(double targetSeconds, double reportedPositionSeconds, double? frameRate = null)
    {
        if (!double.IsFinite(targetSeconds) || !double.IsFinite(reportedPositionSeconds)) return false;
        var tolerance = frameRate is > 0 && double.IsFinite(frameRate.Value)
            ? Math.Max(SeekPositionToleranceSeconds, 0.5 / frameRate.Value)
            : SeekPositionToleranceSeconds;
        return Math.Abs(reportedPositionSeconds - targetSeconds) <= tolerance;
    }

    internal sealed record PendingSeek(MpvSession Session, double TargetSeconds, long Generation);

    public async Task SeekAsync(double seconds)
    {
        var session = _session;
        if (session is null) return;
        var pending = BeginSeek(session, seconds);
        var generation = _seekGeneration;
        try
        {
            await session.SeekAsync(seconds, _lifetime.Token);
            if (pending is not null) _ = VerifyPausedSeekAsync(pending);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (pending is not null && IsCurrent(pending))
            {
                _pendingSeek = null;
                PositionConfirmed?.Invoke(session, session.PositionSeconds);
            }
            if (generation == _seekGeneration && ReferenceEquals(_session, session))
                Failed?.Invoke($"Seek failed: {ex.Message}");
        }
    }

    public async Task StepAsync(double seconds, bool frameStep)
    {
        var session = _session;
        if (session is null) return;
        var generation = ++_seekGeneration;
        _pendingSeek = null;
        if (frameStep) await session.StepFrameAsync(seconds > 0, _lifetime.Token);
        else await session.SeekRelativeAsync(seconds, _lifetime.Token);
        if (session.IsPaused) _ = AlignPausedStepAsync(session, generation);
    }

    public async Task TogglePauseAsync()
    {
        var session = _session;
        if (session is not null) await session.SetPauseAsync(!session.IsPaused, _lifetime.Token);
    }

    public async Task SetSpeedAsync(double speed)
    {
        var session = _session;
        if (session is not null) await session.SetSpeedAsync(speed, _lifetime.Token);
    }

    public Task QueueKeyboardSpeedAsync(decimal target)
    {
        var session = _session;
        if (session is null) return Task.CompletedTask;
        _pendingKeyboardSpeed = target;
        _pendingKeyboardSpeedSession = session;
        if (_keyboardSpeedWriteActive) return Task.CompletedTask;
        _keyboardSpeedWriteActive = true;
        return DrainKeyboardSpeedAsync(session, _keyboardSpeedGeneration);
    }

    public void ClearKeyboardSpeed()
    {
        _pendingKeyboardSpeed = null;
        _pendingKeyboardSpeedSession = null;
        _keyboardSpeedGeneration++;
        _keyboardSpeedWriteActive = false;
    }

    private async Task DrainKeyboardSpeedAsync(MpvSession session, long generation)
    {
        try
        {
            decimal? sent = null;
            while (ReferenceEquals(_session, session) && generation == _keyboardSpeedGeneration)
            {
                var target = _pendingKeyboardSpeed;
                if (target is null || !ReferenceEquals(_pendingKeyboardSpeedSession, session) || target == sent) break;
                sent = target;
                await SetSpeedAsync((double)target.Value);
                if (_pendingKeyboardSpeed == sent) break;
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or ArgumentException)
        {
            if (generation == _keyboardSpeedGeneration && ReferenceEquals(_session, session))
                Failed?.Invoke($"Speed change failed: {ex.Message}");
        }
        if (generation == _keyboardSpeedGeneration) _keyboardSpeedWriteActive = false;
    }

    public async Task SetDirectionAsync(bool forward)
    {
        var session = _session;
        if (session is not null) await session.SetPlayDirectionAsync(forward, _lifetime.Token);
    }

    public void Execute(EditorPlaybackCommand command)
    {
        if (_disposed || command.PlaybackGeneration != _generation || _session is null) return;
        _ = ExecuteCoreAsync(command);
    }

    private async Task ExecuteCoreAsync(EditorPlaybackCommand command)
    {
        try
        {
            switch (command)
            {
                case SeekPlaybackCommand seek: await SeekAsync(seek.Seconds); break;
                case TogglePlaybackCommand: await TogglePauseAsync(); break;
                case StepPlaybackCommand step: await StepAsync(step.Seconds, step.FrameStep); break;
                case SetPlaybackSpeedCommand speed: await SetSpeedAsync(speed.Speed); break;
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or ArgumentException)
        {
            if (!_disposed && command.PlaybackGeneration == _generation)
                Failed?.Invoke($"Playback command failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        ShutdownCore(terminateOwned: true);
        _disposed = true;
        _lifetime.Dispose();
        Attached = null;
        Detached = null;
        Disconnected = null;
        Failed = null;
        StateChanged = null;
    }
}

internal interface IPlaybackProcessHost
{
    object Start(string executable, IReadOnlyList<string> arguments);
    bool IsRunning(object process);
    void Terminate(object process);
}

internal sealed class SystemPlaybackProcessHost : IPlaybackProcessHost
{
    public object Start(string executable, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo { FileName = executable, UseShellExecute = false };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new IOException("The player process could not be started.");
    }

    public bool IsRunning(object process) => process is Process p && !p.HasExited;

    public void Terminate(object process)
    {
        if (process is not Process p) return;
        try { if (!p.HasExited) p.Kill(); }
        catch (InvalidOperationException) { }
        p.Dispose();
    }
}
