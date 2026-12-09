using System.Diagnostics;

namespace ScriptSyncPilot.FunscriptEditor;

internal sealed record FilmstripFramePipelineOutcome(IReadOnlyList<string> Failures)
{
    public bool Succeeded => Failures.Count == 0;
}

/// <summary>Connects bounded range extraction, cache ownership, UI publication, and source lifecycle.</summary>
internal sealed class FilmstripFramePipeline : IDisposable
{
    private readonly FilmstripFrameCache _cache;
    private readonly FilmstripFrameRequestScheduler _scheduler;
    private readonly FilmstripControl _control;
    private readonly Func<ProcessStartInfo, IRangeExtractionProcess>? _rangeProcessFactory;
    private readonly FilmstripSourceLifecycle _sourceLifecycle = new();
    private readonly object _requestGate = new();
    private HashSet<FilmstripCacheKey> _activeRequestKeys = [];
    private bool _disposed;

    public FilmstripFramePipeline(
        FilmstripControl control,
        int cacheCapacity = 256,
        int maxConcurrency = 2,
        Func<ProcessStartInfo, IRangeExtractionProcess>? rangeProcessFactory = null)
    {
        _control = control;
        _cache = new FilmstripFrameCache(cacheCapacity);
        _scheduler = new FilmstripFrameRequestScheduler(maxConcurrency);
        _rangeProcessFactory = rangeProcessFactory;
    }

    public async Task<FilmstripFramePipelineOutcome> RequestVisibleRangeAsync(
        string mediaPath, string ffmpegPath, IReadOnlyList<FilmstripFrameRequest> requests)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var keys = requests.Select(request => FilmstripCacheKey.Create(request.Source, request.TimestampSeconds,
            request.SampleIntervalSeconds, request.PresentationMode)).ToArray();
        lock (_requestGate)
        {
            var requestKeys = keys.ToHashSet();
            if (!_activeRequestKeys.SetEquals(requestKeys)) _activeRequestKeys = requestKeys;
        }
        if (requests.Count > 0 && _sourceLifecycle.Activate(requests[0].Source, requests[0].RangeGeneration))
            _control.ResetSource(requests[0].Source);
        _control.SetUnavailable(false);
        _control.SetLoadingStates(keys);
        var outcome = new FilmstripFramePipelineOutcome([]);
        await _scheduler.ScheduleBatchAsync(requests, async (bounded, token) =>
        {
            outcome = await ProcessRangeAsync(mediaPath, ffmpegPath, bounded, token).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return outcome;
    }

    private async Task<FilmstripFramePipelineOutcome> ProcessRangeAsync(string mediaPath, string ffmpegPath,
        IReadOnlyList<FilmstripFrameRequest> requests, CancellationToken token)
    {
        if (requests.Count == 0 || !IsCurrent(requests[0], token)) return new([]);
        try
        {
            var pending = new List<FilmstripFrameRequest>(requests.Count);
            foreach (var request in requests)
            {
                var key = FilmstripCacheKey.Create(request.Source, request.TimestampSeconds,
                    request.SampleIntervalSeconds, request.PresentationMode);
                if (_cache.TryAcquire(key, out var cached) && cached is not null)
                    PublishFrameIfCurrent(key, request, token, cached);
                else
                    pending.Add(request);
            }
            if (pending.Count == 0) return new([]);
            var extraction = await RangeExtractionPrototype.ExtractFramesAsync(
                mediaPath, ffmpegPath, pending, 60, token, _rangeProcessFactory).ConfigureAwait(false);
            var failures = new List<string>();
            if (extraction.Failure is not null) failures.Add(extraction.Failure);
            foreach (var result in extraction.Frames)
            {
                var request = result.Request;
                var key = FilmstripCacheKey.Create(request.Source, request.TimestampSeconds,
                    request.SampleIntervalSeconds, request.PresentationMode);
                if (!IsCurrent(request, token)) { result.Frame?.Dispose(); continue; }
                if (result.Frame is null)
                {
                    _control.PublishFailure(key, () => IsCurrent(request, token));
                    failures.Add(result.Failure ?? "A requested thumbnail could not be extracted.");
                    continue;
                }
                try { _cache.Put(key, result.Frame); }
                catch { result.Frame.Dispose(); throw; }
                if (_cache.TryAcquire(key, out var lease) && lease is not null)
                    PublishFrameIfCurrent(key, request, token, lease);
            }
            return new(failures.Distinct().ToArray());
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new([]);
        }
        catch (Exception exception)
        {
            foreach (var request in requests)
            {
                var key = FilmstripCacheKey.Create(request.Source, request.TimestampSeconds,
                    request.SampleIntervalSeconds, request.PresentationMode);
                if (IsCurrent(request, token))
                    _control.PublishFailure(key, () => IsCurrent(request, token));
            }
            return new([$"{exception.GetType().Name}: {exception.Message}"]);
        }
    }

    private void PublishFrameIfCurrent(FilmstripCacheKey key, FilmstripFrameRequest request,
        CancellationToken token, FilmstripFrameLease lease)
    {
        if (IsCurrent(request, token))
            _control.PublishLease(key, lease, FilmstripFrameVisualState.Ready,
                () => IsCurrent(request, token));
        else lease.Dispose();
    }

    public void ResetSource(FilmstripSourceIdentity? source = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_requestGate) _activeRequestKeys.Clear();
        _sourceLifecycle.Reset(source);
        _scheduler.CancelCurrent();
        _control.ResetSource(source);
        _cache.Clear();
    }

    private bool IsCurrent(FilmstripFrameRequest request, CancellationToken token)
    {
        if (!_scheduler.IsCurrent(token) || !_sourceLifecycle.IsCurrent(request.Source, request.RangeGeneration))
            return false;
        var key = FilmstripCacheKey.Create(request.Source, request.TimestampSeconds,
            request.SampleIntervalSeconds, request.PresentationMode);
        lock (_requestGate) return _activeRequestKeys.Contains(key);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scheduler.Dispose();
        _cache.Dispose();
    }
}
