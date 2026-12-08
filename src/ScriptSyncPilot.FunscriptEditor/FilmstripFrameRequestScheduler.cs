namespace ScriptSyncPilot.FunscriptEditor;

internal readonly record struct FilmstripFrameRequest(
    FilmstripSourceIdentity Source,
    double TimestampSeconds,
    double SampleIntervalSeconds,
    string PresentationMode,
    long RangeGeneration = 0);

internal sealed record FilmstripFrameRangeRequest
{
    private FilmstripFrameRangeRequest(
        FilmstripSourceIdentity source,
        double startSeconds,
        double endSeconds,
        int maximumFrames,
        string presentationMode)
    {
        Source = source;
        StartSeconds = startSeconds;
        EndSeconds = endSeconds;
        MaximumFrames = maximumFrames;
        PresentationMode = presentationMode;
    }

    public FilmstripSourceIdentity Source { get; }
    public double StartSeconds { get; }
    public double EndSeconds { get; }
    public int MaximumFrames { get; }
    public string PresentationMode { get; }

    public static FilmstripFrameRangeRequest Create(
        FilmstripSourceIdentity source,
        double startSeconds,
        double endSeconds,
        int maximumFrames,
        string presentationMode)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(presentationMode);
        if (!double.IsFinite(startSeconds) || startSeconds < 0
            || !double.IsFinite(endSeconds) || endSeconds < startSeconds)
            throw new ArgumentOutOfRangeException(nameof(startSeconds));
        if (maximumFrames <= 0) throw new ArgumentOutOfRangeException(nameof(maximumFrames));
        return new(source, startSeconds, endSeconds, maximumFrames, presentationMode);
    }
}

internal static class FilmstripFrameSequence
{
    public static IReadOnlyList<FilmstripFrame> Validate(
        FilmstripFrameRangeRequest request,
        IReadOnlyList<FilmstripFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count > request.MaximumFrames)
            throw new InvalidDataException("The frame source exceeded the bounded request.");

        double previousTimestamp = double.NegativeInfinity;
        long previousIndex = -1;
        foreach (var frame in frames)
        {
            if (frame.Source != request.Source
                || frame.TimestampSeconds < request.StartSeconds
                || frame.TimestampSeconds > request.EndSeconds
                || frame.TimestampSeconds < previousTimestamp
                || (frame.FrameIndex >= 0 && frame.FrameIndex <= previousIndex))
                throw new InvalidDataException("The frame source returned invalid or stale frame metadata.");
            previousTimestamp = frame.TimestampSeconds;
            if (frame.FrameIndex >= 0) previousIndex = frame.FrameIndex;
        }

        return frames;
    }
}

internal static class FilmstripFrameRequestPlanner
{
    public const int MaximumFallbackRequests = 64;

    public static IReadOnlyList<FilmstripFrameRequest> PlanVisibleRange(
        FilmstripSourceIdentity source,
        double visibleStartSeconds,
        double visibleEndSeconds,
        double sampleIntervalSeconds,
        double prefetchSeconds,
        double durationSeconds,
        string presentationMode,
        int maximumRequests = MaximumFallbackRequests)
    {
        if (!double.IsFinite(visibleStartSeconds) || !double.IsFinite(visibleEndSeconds)
            || !double.IsFinite(sampleIntervalSeconds) || sampleIntervalSeconds <= 0
            || !double.IsFinite(prefetchSeconds) || prefetchSeconds < 0
            || !double.IsFinite(durationSeconds) || durationSeconds < 0)
            throw new ArgumentOutOfRangeException();
        if (visibleEndSeconds < visibleStartSeconds)
            throw new ArgumentException("The visible end must not precede the visible start.");
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(presentationMode);
        if (maximumRequests <= 0)
            throw new ArgumentOutOfRangeException(nameof(maximumRequests));

        var start = Math.Max(0, visibleStartSeconds - prefetchSeconds);
        var end = Math.Min(durationSeconds, visibleEndSeconds + prefetchSeconds);
        var firstBucket = Math.Max(0, (long)Math.Floor(start / sampleIntervalSeconds));
        var lastBucket = Math.Max(firstBucket, (long)Math.Ceiling(end / sampleIntervalSeconds));
        var requests = new List<FilmstripFrameRequest>(Math.Min(maximumRequests, 64));
        for (var bucket = firstBucket; bucket <= lastBucket && requests.Count < maximumRequests; bucket++)
        {
            var timestamp = bucket * sampleIntervalSeconds;
            if (timestamp > durationSeconds) break;
            requests.Add(new(source, timestamp, sampleIntervalSeconds, presentationMode));
        }
        return requests;
    }
}

/// <summary>Reconciles the active filmstrip requests while preserving shared work and bounded concurrency.</summary>
internal sealed class FilmstripFrameRequestScheduler : IDisposable
{
    public const int MaximumQueuedRequests = FilmstripFrameRequestPlanner.MaximumFallbackRequests;

    private readonly object _gate = new();
    private readonly SemaphoreSlim _concurrency;
    private readonly Dictionary<RequestKey, ScheduledRequest> _activeRequests = new();
    private CancellationTokenSource? _activeBatchCancellation;
    private volatile bool _disposed;

    public FilmstripFrameRequestScheduler(int maxConcurrency)
    {
        if (maxConcurrency <= 0) throw new ArgumentOutOfRangeException(nameof(maxConcurrency));
        _concurrency = new SemaphoreSlim(maxConcurrency, maxConcurrency);
    }

    public Task ScheduleAsync(
        IReadOnlyList<FilmstripFrameRequest> requests,
        Func<FilmstripFrameRequest, CancellationToken, Task> requestFrame)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(requestFrame);
        var boundedRequests = requests
            .DistinctBy(request => RequestKey.Create(request))
            .Take(MaximumQueuedRequests)
            .ToArray();
        var desiredKeys = boundedRequests.Select(RequestKey.Create).ToHashSet();
        var cancelled = new List<ScheduledRequest>();
        var started = new List<(RequestKey Key, ScheduledRequest Request)>();
        ScheduledRequest[] current;
        lock (_gate)
        {
            ThrowIfDisposed();

            foreach (var (key, active) in _activeRequests.ToArray())
            {
                if (desiredKeys.Contains(key)) continue;
                _activeRequests.Remove(key);
                cancelled.Add(active);
            }

            foreach (var request in boundedRequests)
            {
                var key = RequestKey.Create(request);
                if (_activeRequests.ContainsKey(key)) continue;
                var scheduled = new ScheduledRequest(request, requestFrame);
                _activeRequests.Add(key, scheduled);
                started.Add((key, scheduled));
            }

            current = boundedRequests
                .Select(request => _activeRequests[RequestKey.Create(request)])
                .ToArray();
        }

        foreach (var scheduled in cancelled)
            Cancel(scheduled);
        foreach (var (key, scheduled) in started)
            _ = RunRequestAsync(key, scheduled);

        return Task.WhenAll(current.Select(scheduled => scheduled.Completion.Task));
    }

    public Task ScheduleBatchAsync(
        IReadOnlyList<FilmstripFrameRequest> requests,
        Func<IReadOnlyList<FilmstripFrameRequest>, CancellationToken, Task> processBatch)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(processBatch);
        var boundedRequests = requests
            .DistinctBy(request => RequestKey.Create(request))
            .Take(MaximumQueuedRequests)
            .ToArray();
        CancellationTokenSource batchCancellation;
        lock (_gate)
        {
            ThrowIfDisposed();
            _activeBatchCancellation?.Cancel();
            batchCancellation = new CancellationTokenSource();
            _activeBatchCancellation = batchCancellation;
        }

        return RunBatchAsync(boundedRequests, processBatch, batchCancellation);
    }

    private async Task RunBatchAsync(
        IReadOnlyList<FilmstripFrameRequest> requests,
        Func<IReadOnlyList<FilmstripFrameRequest>, CancellationToken, Task> processBatch,
        CancellationTokenSource cancellation)
    {
        try
        {
            await processBatch(requests, cancellation.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeBatchCancellation, cancellation))
                    _activeBatchCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private async Task RunRequestAsync(RequestKey key, ScheduledRequest scheduled)
    {
        var cancelled = false;
        Exception? failure = null;
        try
        {
            await _concurrency.WaitAsync(scheduled.Token).ConfigureAwait(false);
            try
            {
                await scheduled.RequestFrame(scheduled.Request, scheduled.Token).ConfigureAwait(false);
            }
            finally
            {
                _concurrency.Release();
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            lock (_gate)
            {
                if (_activeRequests.TryGetValue(key, out var current)
                    && ReferenceEquals(current, scheduled))
                    _activeRequests.Remove(key);
            }
            scheduled.Cancellation.Dispose();
        }

        if (cancelled)
            scheduled.Completion.TrySetCanceled();
        else if (failure is not null)
            scheduled.Completion.TrySetException(failure);
        else
            scheduled.Completion.TrySetResult();
    }

    /// <summary>Returns whether an extraction's cancellation token is still active.</summary>
    public bool IsCurrent(CancellationToken requestToken) =>
        !requestToken.IsCancellationRequested && !_disposed;

    public void CancelCurrent()
    {
        ScheduledRequest[] cancelled;
        lock (_gate)
        {
            cancelled = _activeRequests.Values.ToArray();
            _activeRequests.Clear();
            _activeBatchCancellation?.Cancel();
        }
        foreach (var scheduled in cancelled)
            Cancel(scheduled);
    }

    public void Dispose()
    {
        ScheduledRequest[] cancelled;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            cancelled = _activeRequests.Values.ToArray();
            _activeRequests.Clear();
            _activeBatchCancellation?.Cancel();
            _activeBatchCancellation = null;
        }
        foreach (var scheduled in cancelled)
            Cancel(scheduled);
    }

    private static void Cancel(ScheduledRequest scheduled)
    {
        try { scheduled.Cancellation.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(FilmstripFrameRequestScheduler));
    }

    private sealed class ScheduledRequest
    {
        public ScheduledRequest(
            FilmstripFrameRequest request,
            Func<FilmstripFrameRequest, CancellationToken, Task> requestFrame)
        {
            Request = request;
            RequestFrame = requestFrame;
            Token = Cancellation.Token;
        }

        public FilmstripFrameRequest Request { get; }
        public Func<FilmstripFrameRequest, CancellationToken, Task> RequestFrame { get; }
        public CancellationToken Token { get; }
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationTokenSource Cancellation { get; } = new();
    }

    private readonly record struct RequestKey(
        FilmstripSourceIdentity Source,
        double TimestampSeconds,
        double SampleIntervalSeconds,
        string PresentationMode)
    {
        public static RequestKey Create(FilmstripFrameRequest request) =>
            new(request.Source, request.TimestampSeconds, request.SampleIntervalSeconds, request.PresentationMode);
    }
}
