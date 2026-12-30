using System.Diagnostics;
using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.FunscriptEditor;

/// <summary>Owns the playback connection, command lifetime, and any player process launched by this editor.</summary>
internal sealed class EditorPlaybackWorkflow : IDisposable
{
    private const decimal KeyboardSpeedMinimum = 0.10m;
    private const decimal KeyboardSpeedMaximum = 5.00m;
    private const decimal KeyboardSpeedIncrement = 0.05m;
    private const int KeyboardSpeedDecimalPlaces = 2;
    private const double SeekPositionToleranceSeconds = 0.0005;
    private const int PendingSeekVerificationDelayMs = 200;
    private const int PendingSeekVerificationTimeoutMs = 2500;
    private const int PendingSeekQueryTimeoutMs = 500;
    private const int PendingSeekRetryDelayMs = 150;
    private readonly Func<IEditorPlaybackAdapter> _createSession;
    private readonly IPlaybackProcessHost _processHost;
    private readonly SemaphoreSlim _transitionGate = new(1, 1);
    private readonly object _lifecycleSync = new();
    private CancellationTokenSource _lifetime = new();
    private IEditorPlaybackAdapter? _session;
    private string? _activePipe;
    private string? _ownedPipe;
    private object? _ownedProcess;
    private double _displayPositionSeconds;
    private long _displayPositionGeneration;
    private double? _observedFrameRate;
    private long _generation;
    private long _lifecycleGeneration;
    private long _seekGeneration;
    private PendingSeek? _pendingSeek;
    private decimal? _pendingKeyboardSpeed;
    private IEditorPlaybackAdapter? _pendingKeyboardSpeedSession;
    private bool _keyboardSpeedWriteActive;
    private long _keyboardSpeedGeneration;
    private bool _keypadDirectionForward = true;
    private bool _keypadWholeNumberMode = true;
    private bool _isTransitioning;
    private bool _disposed;

    public EditorPlaybackWorkflow(Func<IEditorPlaybackAdapter> createSession, IPlaybackProcessHost processHost)
    {
        _createSession = createSession ?? throw new ArgumentNullException(nameof(createSession));
        _processHost = processHost ?? throw new ArgumentNullException(nameof(processHost));
    }

    public event Action? Attached;
    public event Action? Disconnected;
    public event Action<string>? Failed;
    public event Action? StateChanged;
    public string? ActivePipe => _activePipe;
    public long Generation => _generation;
    public decimal? PendingKeyboardSpeed => _pendingKeyboardSpeed;
    public bool KeypadDirectionForward => _keypadDirectionForward;
    public bool KeypadWholeNumberMode => _keypadWholeNumberMode;
    public bool IsConnected => _session is not null;
    public bool IsTransitioning => _isTransitioning;
    public bool IsPaused => _session?.IsPaused ?? true;
    public double PositionSeconds => _session is null || _displayPositionGeneration != _generation ? 0 : _displayPositionSeconds;
    public double DurationSeconds => _session?.DurationSeconds ?? 0;
    public double? FrameRate => _session is null ? null : _observedFrameRate ?? _session.FrameRate;
    public double? Speed => _session?.Speed;

    public async Task LaunchAsync(string executable, string videoPath, string pipe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentException.ThrowIfNullOrWhiteSpace(videoPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(pipe);
        var lifecycleGeneration = Volatile.Read(ref _lifecycleGeneration);
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        _isTransitioning = true;
        StateChanged?.Invoke();
        try
        {
            if (!IsLifecycleCurrent(lifecycleGeneration)) return;
            ShutdownCore(terminateOwned: true);
            try
            {
                var process = _processHost.Start(executable,
                    [$"--input-ipc-server={pipe}", "--pause", "--speed=1", videoPath]);
                lock (_lifecycleSync)
                {
                    if (_disposed || lifecycleGeneration != _lifecycleGeneration)
                    {
                        _processHost.Terminate(process);
                        return;
                    }
                    _ownedProcess = process;
                    _ownedPipe = pipe;
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
            {
                Failed?.Invoke($"Failed to launch mpv ('{executable}'): {ex.Message}");
                return;
            }

            await AttachCoreAsync(pipe, lifecycleGeneration).ConfigureAwait(false);
        }
        finally
        {
            _isTransitioning = false;
            StateChanged?.Invoke();
            _transitionGate.Release();
        }
    }

    public async Task AttachAsync(string pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        var lifecycleGeneration = Volatile.Read(ref _lifecycleGeneration);
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        _isTransitioning = true;
        StateChanged?.Invoke();
        try
        {
            if (!IsLifecycleCurrent(lifecycleGeneration)) return;
            var preserveOwned = _ownedProcess is not null && _processHost.IsRunning(_ownedProcess)
                && string.Equals(pipe, _ownedPipe, StringComparison.OrdinalIgnoreCase);
            ShutdownCore(terminateOwned: !preserveOwned);
            await AttachCoreAsync(pipe, lifecycleGeneration).ConfigureAwait(false);
        }
        finally
        {
            _isTransitioning = false;
            StateChanged?.Invoke();
            _transitionGate.Release();
        }
    }

    public void Detach() => InvalidateAndShutdown(terminateOwned: false);

    public void Shutdown() => InvalidateAndShutdown(terminateOwned: true);

    private bool IsLifecycleCurrent(long generation)
    {
        lock (_lifecycleSync) return !_disposed && generation == _lifecycleGeneration;
    }

    private void InvalidateAndShutdown(bool terminateOwned)
    {
        lock (_lifecycleSync)
        {
            _lifecycleGeneration++;
            ShutdownCore(terminateOwned);
        }
    }

    private async Task AttachCoreAsync(string pipe, long lifecycleGeneration)
    {
        CancellationTokenSource lifetime;
        IEditorPlaybackAdapter session;
        long generation;
        lock (_lifecycleSync)
        {
            if (_disposed || lifecycleGeneration != _lifecycleGeneration) return;
            lifetime = new CancellationTokenSource();
            _lifetime = lifetime;
            session = _createSession();
            generation = ++_generation;
        }
        session.Disconnected += () =>
        {
            if (!IsCurrent(session, generation)) return;
            Disconnected?.Invoke();
            InvalidateAndShutdown(terminateOwned: true);
        };
        try
        {
            await session.AttachAsync(pipe, lifetime.Token).ConfigureAwait(false);
            if (!IsCurrent(session, generation) || lifetime.IsCancellationRequested)
            {
                session.Dispose();
                return;
            }
            _session = session;
            _activePipe = pipe;
            _displayPositionSeconds = session.PositionSeconds;
            _displayPositionGeneration = generation;
            _observedFrameRate = session.FrameRate;
            session.PositionChanged += seconds =>
            {
                if (!IsCurrent(session, generation) || _pendingSeek is not null) return;
                _displayPositionSeconds = seconds;
                StateChanged?.Invoke();
            };
            session.PauseChanged += paused =>
            {
                if (!IsCurrent(session, generation)) return;
                if (!paused)
                {
                    _pendingSeek = null;
                    _displayPositionSeconds = session.PositionSeconds;
                }
                StateChanged?.Invoke();
            };
            session.DurationChanged += _ => { if (IsCurrent(session, generation)) StateChanged?.Invoke(); };
            session.FrameRateChanged += frameRate =>
            {
                if (!IsCurrent(session, generation)) return;
                _observedFrameRate = frameRate;
                StateChanged?.Invoke();
            };
            session.SpeedChanged += speed =>
            {
                if (!IsCurrent(session, generation)) return;
                if (_pendingKeyboardSpeed is { } pending && Math.Abs((double)pending - speed) < 0.0001)
                    ClearKeyboardSpeed();
                StateChanged?.Invoke();
            };
            Attached?.Invoke();
            StateChanged?.Invoke();
            _ = RefreshFrameRateAsync(session, generation, lifetime.Token);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or ArgumentException)
        {
            session.Dispose();
            if (!IsCurrent(session, generation) || lifetime.IsCancellationRequested) return;
            Failed?.Invoke($"Could not attach to '{pipe}': {ex.Message}");
            if (ReferenceEquals(_lifetime, lifetime)) ShutdownCore(terminateOwned: true);
        }
    }

    private bool IsCurrent(IEditorPlaybackAdapter session, long generation) =>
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
        _displayPositionSeconds = 0;
        _displayPositionGeneration = _generation;
        _observedFrameRate = null;
        try { _lifetime.Cancel(); } catch (ObjectDisposedException) { }
        _lifetime.Dispose();
        previous?.Dispose();
        if (terminateOwned && _ownedProcess is { } process)
        {
            try { _processHost.Terminate(process); }
            catch (Exception ex) { Failed?.Invoke($"Could not stop owned mpv: {ex.Message}"); }
            _ownedProcess = null;
            _ownedPipe = null;
        }
        StateChanged?.Invoke();
    }

    private async Task VerifyPausedSeekAsync(PendingSeek pending)
    {
        try
        {
            var token = _lifetime.Token;
            await Task.Delay(PendingSeekVerificationDelayMs, token).ConfigureAwait(false);
            var deadline = Environment.TickCount64 + PendingSeekVerificationTimeoutMs;
            var retried = false;
            double? last = null;
            while (IsCurrent(pending) && pending.Session.IsPaused)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(PendingSeekQueryTimeoutMs);
                    var actual = await pending.Session.GetPositionAsync(timeout.Token).ConfigureAwait(false);
                    if (!IsCurrent(pending) || !pending.Session.IsPaused) return;
                    last = actual;
                    if (IsPositionNearSeekTarget(pending.TargetSeconds, actual, pending.Session.FrameRate))
                    {
                        _pendingSeek = null;
                        _displayPositionSeconds = actual;
                        StateChanged?.Invoke();
                        return;
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (OperationCanceledException) { }
                if (!IsCurrent(pending) || !pending.Session.IsPaused) return;
                if (!retried)
                {
                    await pending.Session.SeekAsync(pending.TargetSeconds, token).ConfigureAwait(false);
                    retried = true;
                }
                if (Environment.TickCount64 >= deadline)
                {
                    Failed?.Invoke(last is { } actual
                        ? $"mpv did not confirm the requested point at {pending.TargetSeconds:0.000} s (last reported {actual:0.000} s); resuming position updates."
                        : "Could not verify the paused mpv seek; resuming position updates.");
                    _pendingSeek = null;
                    _displayPositionSeconds = pending.TargetSeconds;
                    StateChanged?.Invoke();
                    return;
                }
                await Task.Delay(PendingSeekRetryDelayMs, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or TimeoutException)
        {
            if (IsCurrent(pending))
            {
                Failed?.Invoke($"Could not verify the paused mpv seek: {ex.Message}");
                _pendingSeek = null;
                _displayPositionSeconds = pending.TargetSeconds;
                StateChanged?.Invoke();
            }
        }
    }

    private async Task AlignPausedStepAsync(IEditorPlaybackAdapter session, long generation)
    {
        try
        {
            var token = _lifetime.Token;
            await Task.Delay(PendingSeekVerificationDelayMs, token).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(PendingSeekQueryTimeoutMs);
            var actual = await session.GetPositionAsync(timeout.Token).ConfigureAwait(false);
            if (!token.IsCancellationRequested && generation == _seekGeneration
                && ReferenceEquals(_session, session) && session.IsPaused)
            {
                _displayPositionSeconds = actual;
                StateChanged?.Invoke();
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (generation == _seekGeneration && ReferenceEquals(_session, session))
                Failed?.Invoke($"Could not update the paused seek position: {ex.Message}");
        }
    }

    private PendingSeek? BeginSeek(IEditorPlaybackAdapter session, double targetSeconds)
    {
        var generation = ++_seekGeneration;
        var pending = session.IsPaused ? new PendingSeek(session, targetSeconds, generation) : null;
        _pendingSeek = pending;
        if (pending is not null)
        {
            _displayPositionSeconds = targetSeconds;
            StateChanged?.Invoke();
        }
        return pending;
    }

    private bool IsCurrent(PendingSeek pending) => ReferenceEquals(_pendingSeek, pending)
        && pending.Generation == _seekGeneration && ReferenceEquals(_session, pending.Session);

    internal static bool IsPositionNearSeekTarget(double targetSeconds, double reportedPositionSeconds, double? frameRate = null)
    {
        if (!double.IsFinite(targetSeconds) || !double.IsFinite(reportedPositionSeconds)) return false;
        var tolerance = frameRate is > 0 && double.IsFinite(frameRate.Value)
            ? Math.Max(SeekPositionToleranceSeconds, 0.5 / frameRate.Value)
            : SeekPositionToleranceSeconds;
        return Math.Abs(reportedPositionSeconds - targetSeconds) <= tolerance;
    }

    private sealed record PendingSeek(IEditorPlaybackAdapter Session, double TargetSeconds, long Generation);

    private async Task RefreshFrameRateAsync(IEditorPlaybackAdapter session, long generation, CancellationToken cancellationToken)
    {
        try
        {
            var frameRate = await session.GetFrameRateAsync(cancellationToken).ConfigureAwait(false);
            if (!IsCurrent(session, generation)) return;
            _observedFrameRate = frameRate;
            StateChanged?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // The initial query is best effort; ongoing observations remain authoritative.
        }
    }

    public async Task SeekAsync(double seconds)
    {
        var session = _session;
        if (session is null) return;
        var pending = BeginSeek(session, seconds);
        var generation = _seekGeneration;
        try
        {
            await session.SeekAsync(seconds, _lifetime.Token).ConfigureAwait(false);
            if (pending is not null) _ = VerifyPausedSeekAsync(pending);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (pending is not null && IsCurrent(pending))
            {
                _pendingSeek = null;
                _displayPositionSeconds = session.PositionSeconds;
                StateChanged?.Invoke();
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
        if (frameStep) await session.StepFrameAsync(seconds > 0, _lifetime.Token).ConfigureAwait(false);
        else await session.SeekRelativeAsync(seconds, _lifetime.Token).ConfigureAwait(false);
        if (session.IsPaused) _ = AlignPausedStepAsync(session, generation);
    }

    public async Task TogglePauseAsync()
    {
        var session = _session;
        if (session is not null) await session.SetPauseAsync(!session.IsPaused, _lifetime.Token).ConfigureAwait(false);
    }

    public async Task SetSpeedAsync(double speed)
    {
        var session = _session;
        if (session is null) return;
        ClearKeyboardSpeed();
        StateChanged?.Invoke();
        await WriteSpeedAsync(session, speed).ConfigureAwait(false);
    }

    public async Task AdjustKeyboardSpeedAsync(int direction)
    {
        var session = _session;
        if (session?.Speed is not { } observed || direction is not (-1 or 1)) return;

        var current = _pendingKeyboardSpeed ?? decimal.Round((decimal)observed, KeyboardSpeedDecimalPlaces);
        if ((current > KeyboardSpeedMaximum && direction > 0)
            || (current < KeyboardSpeedMinimum && direction < 0))
            return;
        if (!TryCalculateKeyboardSpeed(current, direction, KeyboardSpeedIncrement,
                KeyboardSpeedMinimum, KeyboardSpeedMaximum, KeyboardSpeedDecimalPlaces, out var target))
            return;
        await QueueKeyboardSpeedAsync(target).ConfigureAwait(false);
    }

    private async Task HandleKeypadInputAsync(Keys key)
    {
        switch (key)
        {
            case Keys.Add:
                _keypadWholeNumberMode = true;
                StateChanged?.Invoke();
                return;
            case Keys.Subtract:
                _keypadWholeNumberMode = false;
                StateChanged?.Invoke();
                return;
            case Keys.Multiply:
            case Keys.Divide:
            {
                var session = _session;
                if (session?.Speed is null) return;
                _keypadDirectionForward = key == Keys.Multiply;
                StateChanged?.Invoke();
                await SetDirectionAsync(_keypadDirectionForward).ConfigureAwait(false);
                return;
            }
        }

        if (key is < Keys.NumPad0 or > Keys.NumPad9 || _session?.Speed is null
            || (_keypadWholeNumberMode && key == Keys.NumPad0)) return;
        var digit = (int)key - (int)Keys.NumPad0;
        if (!TryMapKeypadSpeed(digit, _keypadWholeNumberMode, KeyboardSpeedMinimum,
                KeyboardSpeedMaximum, KeyboardSpeedDecimalPlaces, out var speed))
            return;
        await SetDirectionAsync(_keypadDirectionForward).ConfigureAwait(false);
        await QueueKeyboardSpeedAsync(speed).ConfigureAwait(false);
    }

    internal static bool TryCalculateKeyboardSpeed(
        decimal current,
        int direction,
        decimal increment,
        decimal minimum,
        decimal maximum,
        int decimalPlaces,
        out decimal target)
    {
        target = decimal.Round(current + direction * increment, decimalPlaces);
        target = Math.Clamp(target, minimum, maximum);
        return target != current;
    }

    internal static bool TryMapKeypadSpeed(
        int digit,
        bool wholeNumberMode,
        decimal minimum,
        decimal maximum,
        int decimalPlaces,
        out decimal speed)
    {
        speed = digit == 0 ? 1.0m : wholeNumberMode ? digit : digit / 10m;
        if (digit is < 0 or > 9 || (wholeNumberMode && (digit < 1 || digit > Math.Floor((double)maximum))))
        {
            speed = 0;
            return false;
        }
        speed = decimal.Round(Math.Clamp(speed, minimum, maximum), decimalPlaces);
        return true;
    }

    public Task QueueKeyboardSpeedAsync(decimal target)
    {
        var session = _session;
        if (session is null) return Task.CompletedTask;
        _pendingKeyboardSpeed = target;
        _pendingKeyboardSpeedSession = session;
        StateChanged?.Invoke();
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

    private async Task DrainKeyboardSpeedAsync(IEditorPlaybackAdapter session, long generation)
    {
        try
        {
            decimal? sent = null;
            while (ReferenceEquals(_session, session) && generation == _keyboardSpeedGeneration)
            {
                var target = _pendingKeyboardSpeed;
                if (target is null || !ReferenceEquals(_pendingKeyboardSpeedSession, session) || target == sent) break;
                sent = target;
                await WriteSpeedAsync(session, (double)target.Value).ConfigureAwait(false);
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

    private Task WriteSpeedAsync(IEditorPlaybackAdapter session, double speed) =>
        session.SetSpeedAsync(speed, _lifetime.Token);

    public async Task SetDirectionAsync(bool forward)
    {
        var session = _session;
        if (session is not null) await session.SetPlayDirectionAsync(forward, _lifetime.Token).ConfigureAwait(false);
    }

    public void Execute(EditorPlaybackCommand command)
    {
        if (_disposed || command.PlaybackGeneration != _generation
            || (_session is null && command is not LaunchPlaybackCommand and not AttachPlaybackCommand
                and not StopPlaybackCommand and not KeypadInputCommand)) return;
        _ = ExecuteCoreAsync(command);
    }

    private async Task ExecuteCoreAsync(EditorPlaybackCommand command)
    {
        try
        {
            switch (command)
            {
                case SeekPlaybackCommand seek: await SeekAsync(seek.Seconds).ConfigureAwait(false); break;
                case TogglePlaybackCommand: await TogglePauseAsync().ConfigureAwait(false); break;
                case StepPlaybackCommand step: await StepAsync(step.Seconds, step.FrameStep).ConfigureAwait(false); break;
                case SetPlaybackSpeedCommand speed: await SetSpeedAsync(speed.Speed).ConfigureAwait(false); break;
                case SetPlaybackDirectionCommand direction: await SetDirectionAsync(direction.Forward).ConfigureAwait(false); break;
                case QueueKeyboardSpeedCommand speed: await QueueKeyboardSpeedAsync(speed.Speed).ConfigureAwait(false); break;
                case AdjustPlaybackSpeedCommand speed: await AdjustKeyboardSpeedAsync(speed.Direction).ConfigureAwait(false); break;
                case KeypadInputCommand keypad: await HandleKeypadInputAsync(keypad.Key).ConfigureAwait(false); break;
                case SetDirectionAndQueueSpeedCommand combined:
                    await SetDirectionAsync(combined.Forward).ConfigureAwait(false);
                    await QueueKeyboardSpeedAsync(combined.Speed).ConfigureAwait(false);
                    break;
                case LaunchPlaybackCommand launch: await LaunchAsync(launch.Executable, launch.VideoPath, launch.Pipe).ConfigureAwait(false); break;
                case AttachPlaybackCommand attach: await AttachAsync(attach.Pipe).ConfigureAwait(false); break;
                case DetachPlaybackCommand: Detach(); break;
                case StopPlaybackCommand: Shutdown(); break;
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
        lock (_lifecycleSync)
        {
            if (_disposed) return;
            _disposed = true;
            _lifecycleGeneration++;
            ShutdownCore(terminateOwned: true);
            _lifetime.Dispose();
        }
        Attached = null;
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
