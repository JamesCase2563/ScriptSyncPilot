namespace ScriptSyncPilot.FunscriptEditor;

internal readonly record struct FilmstripFrameRequest(
    FilmstripSourceIdentity Source,
    double TimestampSeconds,
    double SampleIntervalSeconds,
    string PresentationMode);

internal static class FilmstripFrameRequestPlanner
{
    public static IReadOnlyList<FilmstripFrameRequest> PlanVisibleRange(
        FilmstripSourceIdentity source,
        double visibleStartSeconds,
        double visibleEndSeconds,
        double sampleIntervalSeconds,
        double prefetchSeconds,
        double durationSeconds,
        string presentationMode)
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

        var start = Math.Max(0, visibleStartSeconds - prefetchSeconds);
        var end = Math.Min(durationSeconds, visibleEndSeconds + prefetchSeconds);
        var firstBucket = Math.Max(0, (long)Math.Floor(start / sampleIntervalSeconds));
        var lastBucket = Math.Max(firstBucket, (long)Math.Ceiling(end / sampleIntervalSeconds));
        var requests = new List<FilmstripFrameRequest>();
        for (var bucket = firstBucket; bucket <= lastBucket; bucket++)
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
            var tasks = requests.Select(async request =>
            {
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
}
