namespace ScriptSyncPilot.FunscriptEditor;

/// <summary>Connects bounded scheduling, FFmpeg extraction, cache ownership, and the filmstrip surface.</summary>
internal sealed class FilmstripFramePipeline : IDisposable
{
    private readonly FilmstripFrameCache _cache;
    private readonly FilmstripFrameRequestScheduler _scheduler;
    private readonly FilmstripControl _control;
    private readonly FilmstripSourceLifecycle _sourceLifecycle = new();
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
        var worker = new FfmpegFrameWorker(ffmpegPath);
        if (requests.Count > 0
            && _sourceLifecycle.Activate(requests[0].Source, requests[0].RangeGeneration))
            _control.ResetSource(requests[0].Source);
        _control.SetUnavailable(false);
        _control.SetLoadingStates(requests.Select(request => FilmstripCacheKey.Create(
            request.Source,
            request.TimestampSeconds,
            request.SampleIntervalSeconds,
            request.PresentationMode)));

        return _scheduler.ScheduleAsync(requests, (request, token) =>
            ProcessRequestAsync(mediaPath, worker, request, token));
    }

    private async Task ProcessRequestAsync(
        string mediaPath,
        FfmpegFrameWorker worker,
        FilmstripFrameRequest request,
        CancellationToken token)
    {
        if (!IsCurrent(request, token)) return;
        var key = FilmstripCacheKey.Create(
            request.Source,
            request.TimestampSeconds,
            request.SampleIntervalSeconds,
            request.PresentationMode);
        if (TryPublishCachedFrame(key, request, token)) return;

        try
        {
            var frame = await worker.ExtractAsync(mediaPath, request, token).ConfigureAwait(false);
            if (!IsCurrent(request, token))
            {
                frame.Dispose();
                return;
            }

            try
            {
                _cache.Put(key, frame);
            }
            catch
            {
                frame.Dispose();
                throw;
            }

            if (_cache.TryAcquire(key, out var lease) && lease is not null)
                PublishFrameIfCurrent(key, request, token, lease);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch
        {
            if (IsCurrent(request, token))
                _control.PublishFailure(key, () => IsCurrent(request, token));
        }
    }

    private bool TryPublishCachedFrame(
        FilmstripCacheKey key,
        FilmstripFrameRequest request,
        CancellationToken token)
    {
        if (!_cache.TryAcquire(key, out var lease) || lease is null) return false;
        PublishFrameIfCurrent(key, request, token, lease);
        return true;
    }

    private void PublishFrameIfCurrent(
        FilmstripCacheKey key,
        FilmstripFrameRequest request,
        CancellationToken token,
        FilmstripFrameLease lease)
    {
        if (IsCurrent(request, token))
            _control.PublishLease(key, lease, FilmstripFrameVisualState.Ready,
                () => IsCurrent(request, token));
        else
            lease.Dispose();
    }

    public void ResetSource(FilmstripSourceIdentity? source = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _sourceLifecycle.Reset(source);
        _scheduler.CancelCurrent();
        _control.ResetSource(source);
        _cache.Clear();
    }

    private bool IsCurrent(FilmstripFrameRequest request, CancellationToken token)
    {
        return _scheduler.IsCurrent(token)
            && _sourceLifecycle.IsCurrent(request.Source, request.RangeGeneration);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scheduler.Dispose();
        _cache.Dispose();
    }
}
