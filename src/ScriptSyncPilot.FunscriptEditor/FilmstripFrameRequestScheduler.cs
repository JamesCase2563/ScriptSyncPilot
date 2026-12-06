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

/// <summary>Runs one current filmstrip request batch with bounded concurrency.</summary>
internal sealed class FilmstripFrameRequestScheduler : IDisposable
{
    public const int MaximumQueuedRequests = FilmstripFrameRequestPlanner.MaximumFallbackRequests;

    private readonly int _maxConcurrency;
    private readonly object _gate = new();
    private CancellationTokenSource? _batchCancellation;
    private bool _disposed;

    public FilmstripFrameRequestScheduler(int maxConcurrency)
    {
        if (maxConcurrency <= 0) throw new ArgumentOutOfRangeException(nameof(maxConcurrency));
        _maxConcurrency = maxConcurrency;
    }

    public Task ScheduleAsync(
        IReadOnlyList<FilmstripFrameRequest> requests,
        Func<FilmstripFrameRequest, CancellationToken, Task> requestFrame)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(requestFrame);
        CancellationTokenSource batch;
        lock (_gate)
        {
            ThrowIfDisposed();
            _batchCancellation?.Cancel();
            batch = new CancellationTokenSource();
            _batchCancellation = batch;
        }

        return RunBatchAsync(requests, requestFrame, batch);
    }

    private async Task RunBatchAsync(
        IReadOnlyList<FilmstripFrameRequest> requests,
        Func<FilmstripFrameRequest, CancellationToken, Task> requestFrame,
        CancellationTokenSource batch)
    {
        using var concurrency = new SemaphoreSlim(_maxConcurrency, _maxConcurrency);
        try
        {
            // Bound the work before creating task objects.  Viewport changes can
            // arrive faster than extraction completes, so an unbounded input
            // list must not become an unbounded set of waiting tasks.
            var boundedRequests = requests
                .DistinctBy(request => new RequestKey(
                    request.Source,
                    request.TimestampSeconds,
                    request.SampleIntervalSeconds,
                    request.PresentationMode))
                .Take(MaximumQueuedRequests)
                .ToArray();
            var tasks = boundedRequests.Select(async request =>
            {
                // A range can contain the same timestamp more than once after
                // overlapping viewport/prefetch calculations.  The caller's
                // callback is only invoked for the first equivalent request.
                await concurrency.WaitAsync(batch.Token).ConfigureAwait(false);
                try
                {
                    await requestFrame(request, batch.Token).ConfigureAwait(false);
                }
                finally
                {
                    concurrency.Release();
                }
            });
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_batchCancellation, batch)) _batchCancellation = null;
            }
            batch.Dispose();
        }
    }

    /// <summary>
    /// Returns whether a callback result still belongs to the active batch.
    /// Workers should check this before publishing decoded frames, since an
    /// already-running decode may observe cancellation only after it returns.
    /// </summary>
    public bool IsCurrent(CancellationToken batchToken) =>
        !batchToken.IsCancellationRequested && !_disposed;

    public void CancelCurrent()
    {
        lock (_gate) _batchCancellation?.Cancel();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _batchCancellation?.Cancel();
            _batchCancellation = null;
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(FilmstripFrameRequestScheduler));
    }

    private readonly record struct RequestKey(
        FilmstripSourceIdentity Source,
        double TimestampSeconds,
        double SampleIntervalSeconds,
        string PresentationMode);
}
