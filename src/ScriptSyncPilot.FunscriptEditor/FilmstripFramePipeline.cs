namespace ScriptSyncPilot.FunscriptEditor;

/// <summary>Connects bounded scheduling, FFmpeg extraction, cache ownership, and the filmstrip surface.</summary>
internal sealed class FilmstripFramePipeline : IDisposable
{
    private readonly FilmstripFrameCache _cache;
    private readonly FilmstripFrameRequestScheduler _scheduler;
    private readonly FilmstripControl _control;
    private FfmpegFrameWorker? _worker;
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
        _control.SetUnavailable(false);
        foreach (var request in requests)
        {
            _control.SetFrameState(request.TimestampSeconds, FilmstripFrameVisualState.Loading);
        }

        return _scheduler.ScheduleAsync(requests, async (request, token) =>
        {
            var key = FilmstripCacheKey.Create(request.Source, request.TimestampSeconds,
                request.SampleIntervalSeconds, request.PresentationMode);
            if (_cache.TryGet(key, out var cached) && cached is not null)
            {
                _control.PublishFrame(key, cached, FilmstripFrameVisualState.Ready);
                return;
            }

            try
            {
                var frame = await _worker.ExtractAsync(mediaPath, request, token).ConfigureAwait(false);
                if (!_scheduler.IsCurrent(token))
                {
                    frame.Dispose();
                    return;
                }
                _cache.Put(key, frame);
                _control.PublishFrame(key, frame, FilmstripFrameVisualState.Ready);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch
            {
                if (_scheduler.IsCurrent(token))
                    if (!_control.IsDisposed)
                    {
                        try { _control.BeginInvoke(new Action(() => _control.SetFrameState(request.TimestampSeconds, FilmstripFrameVisualState.Failed))); }
                        catch (InvalidOperationException) { }
                    }
            }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scheduler.Dispose();
        _cache.Dispose();
    }
}
