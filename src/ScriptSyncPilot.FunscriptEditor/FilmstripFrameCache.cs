using System.Drawing;

namespace ScriptSyncPilot.FunscriptEditor;

internal readonly record struct FilmstripCacheKey(
    FilmstripSourceIdentity Source,
    long TimestampMilliseconds,
    long SampleIntervalMilliseconds,
    string PresentationMode)
{
    public static FilmstripCacheKey Create(
        FilmstripSourceIdentity source,
        double timestampSeconds,
        double sampleIntervalSeconds,
        string presentationMode)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(presentationMode);
        if (!double.IsFinite(timestampSeconds) || timestampSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(timestampSeconds));
        if (!double.IsFinite(sampleIntervalSeconds) || sampleIntervalSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(sampleIntervalSeconds));

        var intervalMilliseconds = Math.Max(0, (long)Math.Round(sampleIntervalSeconds * 1000));
        var timestampMilliseconds = (long)Math.Round(timestampSeconds * 1000);
        if (intervalMilliseconds > 0)
            timestampMilliseconds = (long)Math.Round(timestampMilliseconds / (double)intervalMilliseconds)
                * intervalMilliseconds;

        return new(source, timestampMilliseconds, intervalMilliseconds, presentationMode);
    }
}

/// <summary>Bounded LRU cache that owns and disposes cached filmstrip frames.</summary>
internal sealed class FilmstripFrameCache : IDisposable
{
    internal sealed class Entry(FilmstripCacheKey key, FilmstripFrame frame)
    {
        public FilmstripCacheKey Key { get; } = key;
        public FilmstripFrame Frame { get; } = frame;
        public long Bytes => (long)Frame.Width * Frame.Height * 4;
        public int LeaseCount;
        public bool Removed;
    }

    private readonly int _capacity;
    private readonly long _byteBudget;
    private readonly object _gate = new();
    private readonly Dictionary<FilmstripCacheKey, LinkedListNode<Entry>> _entries = new();
    private readonly LinkedList<Entry> _lru = new();
    private bool _disposed;

    public FilmstripFrameCache(int capacity, long byteBudget = 16 * 1024 * 1024)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (byteBudget <= 0) throw new ArgumentOutOfRangeException(nameof(byteBudget));
        _capacity = capacity;
        _byteBudget = byteBudget;
    }

    public int Count { get { lock (_gate) return _entries.Count; } }
    public long BytesUsed { get { lock (_gate) return _lru.Sum(entry => entry.Bytes); } }

    public bool TryGet(FilmstripCacheKey key, out FilmstripFrame? frame)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!_entries.TryGetValue(key, out var node))
            {
                frame = null;
                return false;
            }

            _lru.Remove(node);
            _lru.AddFirst(node);
            frame = node.Value.Frame;
            return true;
        }
    }

    public bool TryAcquire(FilmstripCacheKey key, out FilmstripFrameLease? lease)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!_entries.TryGetValue(key, out var node))
            {
                lease = null;
                return false;
            }
            _lru.Remove(node);
            _lru.AddFirst(node);
            node.Value.LeaseCount++;
            lease = new FilmstripFrameLease(this, node.Value);
            return true;
        }
    }

    public bool PutAndAcquire(FilmstripCacheKey key, FilmstripFrame frame, out FilmstripFrameLease? lease)
    {
        Put(key, frame);
        return TryAcquire(key, out lease);
    }

    public void Put(FilmstripCacheKey key, FilmstripFrame frame)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            ArgumentNullException.ThrowIfNull(frame);
            if (frame.IsDisposed) throw new ObjectDisposedException(nameof(frame));

            if (_entries.TryGetValue(key, out var existing))
            {
                if (ReferenceEquals(existing.Value.Frame, frame))
                {
                    _lru.Remove(existing);
                    _lru.AddFirst(existing);
                    return;
                }

                RemoveEntry(existing.Value);
            }

            var node = _lru.AddFirst(new Entry(key, frame));
            _entries.Add(key, node);
            EvictIfNeeded();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            foreach (var entry in _lru.ToArray()) RemoveEntry(entry);
            _lru.Clear();
            _entries.Clear();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var entry in _lru.ToArray()) RemoveEntry(entry);
            _lru.Clear();
            _entries.Clear();
            _disposed = true;
        }
    }

    private void EvictIfNeeded()
    {
        while (_entries.Count > _capacity || _lru.Sum(entry => entry.Bytes) > _byteBudget)
            RemoveEntry(_lru.Last!.Value);
    }

    private void RemoveEntry(Entry entry)
    {
        _entries.Remove(entry.Key);
        var node = _lru.Find(entry);
        if (node is not null) _lru.Remove(node);
        entry.Removed = true;
        if (entry.LeaseCount == 0) entry.Frame.Dispose();
    }

    internal void Release(Entry entry)
    {
        lock (_gate)
        {
            if (entry.LeaseCount > 0) entry.LeaseCount--;
            if (entry.Removed && entry.LeaseCount == 0) entry.Frame.Dispose();
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(FilmstripFrameCache));
    }
}

internal sealed class FilmstripFrameLease : IDisposable
{
    private FilmstripFrameCache? _cache;
    private readonly FilmstripFrameCache.Entry _entry;
    internal FilmstripFrameLease(FilmstripFrameCache cache, FilmstripFrameCache.Entry entry) { _cache = cache; _entry = entry; }
    public FilmstripFrame Frame => _entry.Frame;
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _cache, null) is { } cache)
            cache.Release(_entry);
    }
}
