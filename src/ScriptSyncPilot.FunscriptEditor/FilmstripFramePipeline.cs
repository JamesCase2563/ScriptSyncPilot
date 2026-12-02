namespace ScriptSyncPilot.FunscriptEditor;

/// <summary>Connects bounded scheduling, FFmpeg extraction, cache ownership, and the filmstrip surface.</summary>
internal sealed class FilmstripFramePipeline : IDisposable
{
    private readonly FilmstripFrameCache _cache;
    private readonly FilmstripFrameRequestScheduler _scheduler;
    private readonly FilmstripControl _control;
    private FfmpegFrameWorker? _worker;
    private readonly object _sourceGate = new();
    private FilmstripSourceIdentity? _source;
    private long _sourceGeneration;
    private bool _disposed;

    public FilmstripFramePipeline(FilmstripControl control, int cacheCapacity = 256, int maxConcurrency = 2)
    {
        _control = control;
        _cache = new FilmstripFrameCache(cacheCapacity);
        _scheduler = new FilmstripFrameRequestScheduler(maxConcurrency);
    }

    public Task RequestVisibleRangeAsync(
        string mediaPath,
        string ffmpegPath,
        IReadOnlyList<FilmstripFrameRequest> requests)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _worker = new FfmpegFrameWorker(ffmpegPath);
        var sourceChanged = false;
        lock (_sourceGate)
        {
            if (requests.Count > 0 && (_source is null || _source != requests[0].Source))
            {
                _source = requests[0].Source;
                sourceChanged = true;
            }
        }
        if (sourceChanged) _control.ResetSource(requests[0].Source);
        _control.SetUnavailable(false);
        _control.SetLoadingStates(requests.Select(request => FilmstripCacheKey.Create(
            request.Source,
            request.TimestampSeconds,
            request.SampleIntervalSeconds,
            request.PresentationMode)));

        return _scheduler.ScheduleAsync(requests, async (request, token) =>
        {
            if (!IsCurrent(request, token)) return;
            var key = FilmstripCacheKey.Create(request.Source, request.TimestampSeconds,
                request.SampleIntervalSeconds, request.PresentationMode);
            if (_cache.TryAcquire(key, out var cachedLease) && cachedLease is not null)
            {
                if (IsCurrent(request, token)) _control.PublishLease(key, cachedLease, FilmstripFrameVisualState.Ready);
                else cachedLease.Dispose();
                return;
            }

            try
            {
                var frame = await _worker.ExtractAsync(mediaPath, request, token).ConfigureAwait(false);
                if (!IsCurrent(request, token))
                {
                    frame.Dispose();
                    return;
                }
                _cache.Put(key, frame);
                if (IsCurrent(request, token) && _cache.TryAcquire(key, out var lease) && lease is not null)
                    _control.PublishLease(key, lease, FilmstripFrameVisualState.Ready);
                else
                    frame.Dispose();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch
            {
                if (IsCurrent(request, token))
                    if (!_control.IsDisposed)
                    {
                        try
                        {
                            _control.BeginInvoke(new Action(() =>
                                _control.SetFrameState(key.TimestampMilliseconds / 1000.0, FilmstripFrameVisualState.Failed)));
                        }
                        catch (InvalidOperationException) { }
                    }
            }
        });
    }

    public void ResetSource(FilmstripSourceIdentity? source = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_sourceGate)
        {
            _sourceGeneration++;
            _source = source;
        }
        _scheduler.CancelCurrent();
        _control.ResetSource(source);
        _cache.Clear();
        _worker = null;
    }

    private bool IsCurrent(FilmstripFrameRequest request, CancellationToken token)
    {
        lock (_sourceGate)
        {
            return _scheduler.IsCurrent(token)
                && _source is not null
                && _source == request.Source;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scheduler.Dispose();
        _cache.Dispose();
    }
}
