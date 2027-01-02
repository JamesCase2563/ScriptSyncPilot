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
    private readonly SemaphoreSlim _keypadInputGate = new(1, 1);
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
    private long _stepCompletionRevision;
    private long _lifecycleGeneration;
    private long _seekGeneration;
    private PendingSeek? _pendingSeek;
    private decimal? _pendingKeyboardSpeed;
    private IEditorPlaybackAdapter? _pendingKeyboardSpeedSession;
    private bool _keyboardSpeedWriteActive;
    private long _keyboardSpeedGeneration;
    private bool _keypadDirectionForward = true;
    private bool _keypadWholeNumberMode = true;
    private int _transitionCount;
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
    public long Generation { get { lock (_lifecycleSync) return _generation; } }
    public long StepCompletionRevision { get { lock (_lifecycleSync) return _stepCompletionRevision; } }
    public decimal? PendingKeyboardSpeed => _pendingKeyboardSpeed;
    public bool KeypadDirectionForward { get { lock (_lifecycleSync) return _keypadDirectionForward; } }
    public bool KeypadWholeNumberMode { get { lock (_lifecycleSync) return _keypadWholeNumberMode; } }
    public bool IsConnected => _session is not null;
    public bool IsTransitioning { get { lock (_lifecycleSync) return _transitionCount > 0; } }
    public bool IsPaused { get { lock (_lifecycleSync) return _session?.IsPaused ?? true; } }
    public double PositionSeconds
    {
        get
        {
            lock (_lifecycleSync)
                return _session is null || _displayPositionGeneration != _generation ? 0 : _displayPositionSeconds;
        }
    }
    public double DurationSeconds { get { lock (_lifecycleSync) return _session?.DurationSeconds ?? 0; } }
    public double? FrameRate
    {
        get
        {
            lock (_lifecycleSync)
                return _session is null ? null : _observedFrameRate ?? _session.FrameRate;
        }
    }
    public double? Speed { get { lock (_lifecycleSync) return _session?.Speed; } }

    public EditorPlaybackState CaptureState()
    {
        lock (_lifecycleSync)
        {
            var session = _session;
            return new EditorPlaybackState(
                _generation,
                session is not null,
                session?.IsPaused ?? true,
                session is not null && _displayPositionGeneration == _generation ? _displayPositionSeconds : 0,
                session?.DurationSeconds ?? 0,
                session is null ? null : _observedFrameRate ?? session.FrameRate,
                session?.Speed,
                _activePipe,
                _pendingKeyboardSpeed,
                _transitionCount > 0,
                _keypadDirectionForward,
                _keypadWholeNumberMode,
                _stepCompletionRevision);
        }
    }

    public async Task LaunchAsync(string executable, string videoPath, string pipe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentException.ThrowIfNullOrWhiteSpace(videoPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(pipe);
        var lifecycleGeneration = Volatile.Read(ref _lifecycleGeneration);
        lock (_lifecycleSync) _transitionCount++;
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        StateChanged?.Invoke();
        try
        {
            if (!IsLifecycleCurrent(lifecycleGeneration)) return;
            lock (_lifecycleSync) ShutdownCore(terminateOwned: true);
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
            lock (_lifecycleSync) _transitionCount--;
            StateChanged?.Invoke();
            _transitionGate.Release();
        }
    }

    public async Task AttachAsync(string pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        var lifecycleGeneration = Volatile.Read(ref _lifecycleGeneration);
        lock (_lifecycleSync) _transitionCount++;
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        StateChanged?.Invoke();
        try
        {
            if (!IsLifecycleCurrent(lifecycleGeneration)) return;
            var preserveOwned = _ownedProcess is not null && _processHost.IsRunning(_ownedProcess)
                && string.Equals(pipe, _ownedPipe, StringComparison.OrdinalIgnoreCase);
            lock (_lifecycleSync) ShutdownCore(terminateOwned: !preserveOwned);
            await AttachCoreAsync(pipe, lifecycleGeneration).ConfigureAwait(false);
        }
        finally
        {
            lock (_lifecycleSync) _transitionCount--;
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
            lock (_lifecycleSync)
            {
                if (!IsCurrentUnsafe(session, generation)) return;
                _lifecycleGeneration++;
                ShutdownCore(terminateOwned: true);
            }
        };
        try
        {
            await session.AttachAsync(pipe, lifetime.Token).ConfigureAwait(false);
            lock (_lifecycleSync)
            {
                if (_disposed || generation != _generation || !ReferenceEquals(_lifetime, lifetime)
                    || lifetime.IsCancellationRequested)
                {
                    session.Dispose();
                    return;
                }
                _session = session;
                _activePipe = pipe;
                _displayPositionSeconds = session.PositionSeconds;
                _displayPositionGeneration = generation;
                _observedFrameRate = session.FrameRate;
            }
            session.PositionChanged += seconds =>
            {
                lock (_lifecycleSync)
                {
                    if (!IsCurrentUnsafe(session, generation) || _pendingSeek is not null) return;
                    _displayPositionSeconds = seconds;
                }
                StateChanged?.Invoke();
            };
            session.PauseChanged += paused =>
            {
                lock (_lifecycleSync)
                {
                    if (!IsCurrentUnsafe(session, generation)) return;
                    if (!paused)
                    {
                        _pendingSeek = null;
                        _displayPositionSeconds = session.PositionSeconds;
                    }
                }
                StateChanged?.Invoke();
            };
            session.DurationChanged += _ => { if (IsCurrent(session, generation)) StateChanged?.Invoke(); };
            session.FrameRateChanged += frameRate =>
            {
                lock (_lifecycleSync)
                {
                    if (!IsCurrentUnsafe(session, generation)) return;
                    _observedFrameRate = frameRate;
                }
                StateChanged?.Invoke();
            };
            session.SpeedChanged += speed =>
            {
                lock (_lifecycleSync)
                {
                    if (!IsCurrentUnsafe(session, generation)) return;
                    if (_pendingKeyboardSpeed is { } pending && Math.Abs((double)pending - speed) < 0.0001)
                        ClearKeyboardSpeed();
                }
                StateChanged?.Invoke();
            };
            // Close the gap between the initial snapshot and event subscription. A
            // paused player may not publish another position after this point.
            lock (_lifecycleSync)
            {
                if (IsCurrentUnsafe(session, generation) && _pendingSeek is null)
                    _displayPositionSeconds = session.PositionSeconds;
            }
            Attached?.Invoke();
            StateChanged?.Invoke();
            _ = RefreshFrameRateAsync(session, generation, lifetime.Token);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or ArgumentException)
        {
            session.Dispose();
            if (!IsCurrent(session, generation) || lifetime.IsCancellationRequested) return;
            var reportFailure = false;
            lock (_lifecycleSync)
            {
                if (ReferenceEquals(_lifetime, lifetime) && IsCurrentUnsafe(session, generation))
                {
                    ShutdownCore(terminateOwned: true);
                    reportFailure = true;
                }
            }
            // Report after this failed attachment's cleanup so the session can stamp
            // the diagnostic with the post-cleanup generation for queued delivery.
            if (reportFailure) Failed?.Invoke($"Could not attach to '{pipe}': {ex.Message}");
        }
    }

    private bool IsCurrent(IEditorPlaybackAdapter session, long generation)
    {
        lock (_lifecycleSync) return IsCurrentUnsafe(session, generation);
    }

    private bool IsCurrentUnsafe(IEditorPlaybackAdapter session, long generation) =>
        !_disposed && generation == _generation && (_session is null || ReferenceEquals(_session, session));

    private void ShutdownCore(bool terminateOwned)
    {
        // Invalidate callbacks and cancel outstanding operations before disposing IPC or its process.
        IEditorPlaybackAdapter? previous;
        lock (_lifecycleSync)
        {
            previous = _session;
            _generation++;
            _seekGeneration++;
            _pendingSeek = null;
            _session = null;
            _activePipe = null;
            _displayPositionSeconds = 0;
            _displayPositionGeneration = _generation;
            _observedFrameRate = null;
        }
        ClearKeyboardSpeed();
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

    private async Task VerifyPausedSeekAsync(PendingSeek pending, CancellationToken token)
    {
        try
        {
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
                    var confirmed = false;
                    lock (_lifecycleSync)
                    {
                        if (!IsCurrentPendingUnsafe(pending) || !pending.Session.IsPaused) return;
                        last = actual;
                        if (IsPositionNearSeekTarget(pending.TargetSeconds, actual, pending.Session.FrameRate))
                        {
                            _pendingSeek = null;
                            _displayPositionSeconds = actual;
                            _stepCompletionRevision++;
                            confirmed = true;
                        }
                    }
                    if (confirmed)
                    {
                        StateChanged?.Invoke();
                        return;
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (OperationCanceledException) { }
                if (!IsCurrent(pending) || !pending.Session.IsPaused) return;
                if (!retried)
                {
                    var retryWrite = TryEnqueuePausedSeekRetry(pending, token);
                    if (retryWrite is null) return;
                    await retryWrite.ConfigureAwait(false);
                    retried = true;
                }
                if (Environment.TickCount64 >= deadline)
                {
                    var commitFallback = false;
                    lock (_lifecycleSync)
                    {
                        if (!IsCurrentPendingUnsafe(pending) || !pending.Session.IsPaused) return;
                        _pendingSeek = null;
                        _displayPositionSeconds = pending.TargetSeconds;
                        commitFallback = true;
                    }
                    if (!commitFallback) return;
                    Failed?.Invoke(last is { } actual
                        ? $"mpv did not confirm the requested point at {pending.TargetSeconds:0.000} s (last reported {actual:0.000} s); resuming position updates."
                        : "Could not verify the paused mpv seek; resuming position updates.");
                    StateChanged?.Invoke();
                    return;
                }
                await Task.Delay(PendingSeekRetryDelayMs, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or TimeoutException)
        {
            var current = false;
            lock (_lifecycleSync)
            {
                if (IsCurrentPendingUnsafe(pending))
                {
                    _pendingSeek = null;
                    _displayPositionSeconds = pending.TargetSeconds;
                    current = true;
                }
            }
            if (current)
            {
                StateChanged?.Invoke();
                Failed?.Invoke($"Could not verify the paused mpv seek: {ex.Message}");
            }
        }
    }

    private Task? TryEnqueuePausedSeekRetry(PendingSeek pending, CancellationToken cancellationToken)
    {
        lock (_lifecycleSync)
        {
            if (!IsCurrentPendingUnsafe(pending) || !pending.Session.IsPaused
                || cancellationToken.IsCancellationRequested)
                return null;
            return pending.Session.SeekAsync(pending.TargetSeconds, cancellationToken);
        }
    }

    private async Task AlignPausedStepAsync(IEditorPlaybackAdapter session, long generation,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(PendingSeekVerificationDelayMs, cancellationToken).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(PendingSeekQueryTimeoutMs);
            var actual = await session.GetPositionAsync(timeout.Token).ConfigureAwait(false);
            var committed = false;
            lock (_lifecycleSync)
            {
                if (cancellationToken.IsCancellationRequested || generation != _seekGeneration
                    || !IsActiveSessionUnsafe(session) || !session.IsPaused) return;
                _displayPositionSeconds = actual;
                _stepCompletionRevision++;
                committed = true;
            }
            if (committed)
                StateChanged?.Invoke();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            var current = false;
            lock (_lifecycleSync)
                current = generation == _seekGeneration && IsActiveSessionUnsafe(session);
            if (current)
                Failed?.Invoke($"Could not update the paused seek position: {ex.Message}");
        }
    }

    private bool TryBeginSeek(double targetSeconds, out IEditorPlaybackAdapter session,
        out CancellationToken cancellationToken, out PendingSeek? pending, out long generation,
        out Task transportWrite)
    {
        lock (_lifecycleSync)
        {
            if (_disposed || _session is null)
            {
                session = null!;
                cancellationToken = default;
                pending = null;
                generation = _seekGeneration;
                transportWrite = Task.CompletedTask;
                return false;
            }
            session = _session;
            cancellationToken = _lifetime.Token;
            generation = ++_seekGeneration;
            pending = session.IsPaused ? new PendingSeek(session, targetSeconds, generation) : null;
            _pendingSeek = pending;
            if (pending is not null) _displayPositionSeconds = targetSeconds;
            try
            {
                // Calling the adapter while still holding the admission lock preserves
                // transport enqueue order with later seeks, steps, and relative seeks.
                transportWrite = session.SeekAsync(targetSeconds, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                transportWrite = Task.FromException(ex);
            }
        }
        if (pending is not null) StateChanged?.Invoke();
        return true;
    }

    private bool IsCurrent(PendingSeek pending)
    {
        lock (_lifecycleSync) return IsCurrentPendingUnsafe(pending);
    }

    private bool IsCurrentPendingUnsafe(PendingSeek pending) => ReferenceEquals(_pendingSeek, pending)
        && pending.Generation == _seekGeneration && IsActiveSessionUnsafe(pending.Session);

    private bool IsActiveSessionUnsafe(IEditorPlaybackAdapter session) => !_disposed
        && ReferenceEquals(_session, session);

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
            lock (_lifecycleSync)
            {
                if (!IsCurrentUnsafe(session, generation)) return;
                _observedFrameRate = frameRate;
            }
            StateChanged?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // The initial query is best effort; ongoing observations remain authoritative.
        }
    }

    public async Task SeekAsync(double seconds)
    {
        if (!TryBeginSeek(seconds, out var session, out var cancellationToken, out var pending, out var generation,
                out var transportWrite)) return;
        try
        {
            await transportWrite.ConfigureAwait(false);
            if (pending is not null) _ = VerifyPausedSeekAsync(pending, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            var publishPosition = false;
            var current = false;
            lock (_lifecycleSync)
            {
                if (pending is not null && IsCurrentPendingUnsafe(pending))
                {
                    _pendingSeek = null;
                    _displayPositionSeconds = session.PositionSeconds;
                    publishPosition = true;
                }
                current = generation == _seekGeneration && IsActiveSessionUnsafe(session);
            }
            if (publishPosition)
                StateChanged?.Invoke();
            if (current)
                Failed?.Invoke($"Seek failed: {ex.Message}");
        }
    }

    public async Task StepAsync(double seconds, bool frameStep)
    {
        IEditorPlaybackAdapter? session;
        CancellationToken cancellationToken;
        long generation;
        Task transportWrite;
        lock (_lifecycleSync)
        {
            session = _session;
            if (session is null) return;
            cancellationToken = _lifetime.Token;
            generation = ++_seekGeneration;
            _pendingSeek = null;
            // Admission and adapter enqueue share the same lock so an earlier
            // relative seek or frame step cannot be sent after a newer operation.
            transportWrite = frameStep
                ? session.StepFrameAsync(seconds > 0, cancellationToken)
                : session.SeekRelativeAsync(seconds, cancellationToken);
        }
        await transportWrite.ConfigureAwait(false);
        if (session.IsPaused) _ = AlignPausedStepAsync(session, generation, cancellationToken);
    }

    public async Task TogglePauseAsync()
    {
        var session = _session;
        if (session is not null) await session.SetPauseAsync(!session.IsPaused, _lifetime.Token).ConfigureAwait(false);
    }

    public async Task SetSpeedAsync(double speed)
    {
        if (!TryCaptureSession(out var session, out var sessionGeneration, out var cancellationToken)) return;
        var target = decimal.Round((decimal)speed, KeyboardSpeedDecimalPlaces);
        await QueueKeyboardSpeedAsync(session, sessionGeneration, cancellationToken, target).ConfigureAwait(false);
    }

    public async Task AdjustKeyboardSpeedAsync(int direction)
    {
        if (!TryCaptureSession(out var session, out var sessionGeneration, out var cancellationToken)
            || session.Speed is not { } observed || direction is not (-1 or 1)) return;

        var current = _pendingKeyboardSpeed ?? decimal.Round((decimal)observed, KeyboardSpeedDecimalPlaces);
        if ((current > KeyboardSpeedMaximum && direction > 0)
            || (current < KeyboardSpeedMinimum && direction < 0))
            return;
        if (!TryCalculateKeyboardSpeed(current, direction, KeyboardSpeedIncrement,
                KeyboardSpeedMinimum, KeyboardSpeedMaximum, KeyboardSpeedDecimalPlaces, out var target))
            return;
        await QueueKeyboardSpeedAsync(session, sessionGeneration, cancellationToken, target).ConfigureAwait(false);
    }

    internal async Task HandleKeypadInputAsync(Keys key, long playbackGeneration)
    {
        await _keypadInputGate.WaitAsync().ConfigureAwait(false);
        try
        {
            switch (key)
            {
                case Keys.Add:
                    lock (_lifecycleSync) _keypadWholeNumberMode = true;
                    StateChanged?.Invoke();
                    return;
                case Keys.Subtract:
                    lock (_lifecycleSync) _keypadWholeNumberMode = false;
                    StateChanged?.Invoke();
                    return;
                case Keys.Multiply:
                case Keys.Divide:
                {
                    if (!TryCaptureSession(out var session, out var sessionGeneration, out var cancellationToken,
                            playbackGeneration)
                        || session.Speed is null) return;
                    var forward = key == Keys.Multiply;
                    await session.SetPlayDirectionAsync(forward, cancellationToken).ConfigureAwait(false);
                    var committed = false;
                    lock (_lifecycleSync)
                    {
                        if (!IsActiveSessionUnsafe(session) || _generation != sessionGeneration) return;
                        _keypadDirectionForward = forward;
                        committed = true;
                    }
                    if (committed) StateChanged?.Invoke();
                    return;
                }
            }

            bool wholeNumberMode;
            lock (_lifecycleSync) wholeNumberMode = _keypadWholeNumberMode;
            if (key is < Keys.NumPad0 or > Keys.NumPad9
                || (wholeNumberMode && key == Keys.NumPad0)) return;
            if (!TryCaptureSession(out var activeSession, out var activeGeneration, out var activeToken,
                    playbackGeneration)
                || activeSession.Speed is null) return;
            var digit = (int)key - (int)Keys.NumPad0;
            if (!TryMapKeypadSpeed(digit, wholeNumberMode, KeyboardSpeedMinimum,
                    KeyboardSpeedMaximum, KeyboardSpeedDecimalPlaces, out var speed))
                return;
            bool directionForward;
            lock (_lifecycleSync) directionForward = _keypadDirectionForward;
            await activeSession.SetPlayDirectionAsync(directionForward, activeToken).ConfigureAwait(false);
            if (!IsCurrent(activeSession, activeGeneration)) return;
            await QueueKeyboardSpeedAsync(activeSession, activeGeneration, activeToken, speed).ConfigureAwait(false);
        }
        finally
        {
            _keypadInputGate.Release();
        }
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
        if (!TryCaptureSession(out var session, out var sessionGeneration, out var cancellationToken))
            return Task.CompletedTask;
        return QueueKeyboardSpeedAsync(session, sessionGeneration, cancellationToken, target);
    }

    private Task QueueKeyboardSpeedAsync(IEditorPlaybackAdapter session, long sessionGeneration,
        CancellationToken cancellationToken, decimal target)
    {
        long keyboardGeneration;
        lock (_lifecycleSync)
        {
            if (!IsCurrent(session, sessionGeneration) || cancellationToken.IsCancellationRequested)
                return Task.CompletedTask;
            if (_pendingKeyboardSpeed is null && !_keyboardSpeedWriteActive
                && session.Speed is { } observedSpeed && double.IsFinite(observedSpeed)
                && decimal.Round((decimal)observedSpeed, KeyboardSpeedDecimalPlaces) == target)
                return Task.CompletedTask;
            _pendingKeyboardSpeed = target;
            _pendingKeyboardSpeedSession = session;
            keyboardGeneration = _keyboardSpeedGeneration;
            if (_keyboardSpeedWriteActive)
            {
                StateChanged?.Invoke();
                return Task.CompletedTask;
            }
            _keyboardSpeedWriteActive = true;
        }
        StateChanged?.Invoke();
        return DrainKeyboardSpeedAsync(session, sessionGeneration, keyboardGeneration, cancellationToken);
    }

    public void ClearKeyboardSpeed()
    {
        lock (_lifecycleSync)
        {
            _pendingKeyboardSpeed = null;
            _pendingKeyboardSpeedSession = null;
            _keyboardSpeedGeneration++;
            _keyboardSpeedWriteActive = false;
        }
    }

    private async Task DrainKeyboardSpeedAsync(IEditorPlaybackAdapter session, long sessionGeneration,
        long keyboardGeneration, CancellationToken cancellationToken)
    {
        try
        {
            decimal? sent = null;
            while (true)
            {
                decimal target;
                lock (_lifecycleSync)
                {
                    if (keyboardGeneration != _keyboardSpeedGeneration) return;
                    if (!IsActiveSessionUnsafe(session) || sessionGeneration != _generation
                        || cancellationToken.IsCancellationRequested)
                    {
                        _keyboardSpeedWriteActive = false;
                        return;
                    }
                    if (_pendingKeyboardSpeed is not { } pending
                        || !ReferenceEquals(_pendingKeyboardSpeedSession, session) || pending == sent)
                    {
                        _keyboardSpeedWriteActive = false;
                        return;
                    }
                    target = pending;
                }

                sent = target;
                await WriteSpeedAsync(session, (double)target, cancellationToken).ConfigureAwait(false);

                lock (_lifecycleSync)
                {
                    if (keyboardGeneration != _keyboardSpeedGeneration) return;
                    if (!IsActiveSessionUnsafe(session) || sessionGeneration != _generation
                        || cancellationToken.IsCancellationRequested)
                    {
                        _keyboardSpeedWriteActive = false;
                        return;
                    }
                    if (_pendingKeyboardSpeed == sent && ReferenceEquals(_pendingKeyboardSpeedSession, session))
                    {
                        _keyboardSpeedWriteActive = false;
                        return;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or ArgumentException)
        {
            var clearedCurrentTarget = false;
            lock (_lifecycleSync)
            {
                if (keyboardGeneration == _keyboardSpeedGeneration && IsCurrent(session, sessionGeneration))
                {
                    _pendingKeyboardSpeed = null;
                    _pendingKeyboardSpeedSession = null;
                    _keyboardSpeedWriteActive = false;
                    clearedCurrentTarget = true;
                }
            }
            if (clearedCurrentTarget)
            {
                StateChanged?.Invoke();
                Failed?.Invoke($"Speed change failed: {ex.Message}");
            }
        }
    }

    private Task WriteSpeedAsync(IEditorPlaybackAdapter session, double speed, CancellationToken cancellationToken) =>
        session.SetSpeedAsync(speed, cancellationToken);

    public async Task SetDirectionAsync(bool forward)
    {
        if (!TryCaptureSession(out var session, out _, out var cancellationToken)) return;
        await session.SetPlayDirectionAsync(forward, cancellationToken).ConfigureAwait(false);
    }

    internal async Task SetDirectionAndQueueSpeedAsync(bool forward, decimal speed, long playbackGeneration)
    {
        if (!TryCaptureSession(out var session, out var sessionGeneration, out var cancellationToken,
                playbackGeneration)) return;
        await session.SetPlayDirectionAsync(forward, cancellationToken).ConfigureAwait(false);
        if (!IsCurrent(session, sessionGeneration)) return;
        await QueueKeyboardSpeedAsync(session, sessionGeneration, cancellationToken, speed).ConfigureAwait(false);
    }

    private bool TryCaptureSession(out IEditorPlaybackAdapter session, out long generation,
        out CancellationToken cancellationToken, long? expectedGeneration = null)
    {
        lock (_lifecycleSync)
        {
            if (_disposed || _session is null)
            {
                session = null!;
                generation = _generation;
                cancellationToken = default;
                return false;
            }
            session = _session!;
            generation = _generation;
            cancellationToken = _lifetime.Token;
            return session is not null
                && (expectedGeneration is null || generation == expectedGeneration.Value);
        }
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
                case KeypadInputCommand keypad:
                    await HandleKeypadInputAsync(keypad.Key, keypad.PlaybackGeneration).ConfigureAwait(false);
                    break;
                case SetDirectionAndQueueSpeedCommand combined:
                    await SetDirectionAndQueueSpeedAsync(combined.Forward, combined.Speed,
                        combined.PlaybackGeneration).ConfigureAwait(false);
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
