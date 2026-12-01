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
    private sealed class Entry(FilmstripCacheKey key, FilmstripFrame frame)
    {
        public FilmstripCacheKey Key { get; } = key;
        public FilmstripFrame Frame { get; } = frame;
        public long Bytes => (long)Frame.Width * Frame.Height * 4;
    }

    private readonly int _capacity;
    private readonly long _byteBudget;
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

    public int Count => _entries.Count;
    public long BytesUsed => _lru.Sum(entry => entry.Bytes);

    public bool TryGet(FilmstripCacheKey key, out FilmstripFrame? frame)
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

    public void Put(FilmstripCacheKey key, FilmstripFrame frame)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.IsDisposed)
            throw new ObjectDisposedException(nameof(frame));

        if (_entries.TryGetValue(key, out var existing))
        {
            if (ReferenceEquals(existing.Value.Frame, frame))
            {
                _lru.Remove(existing);
                _lru.AddFirst(existing);
                return;
            }

            _entries.Remove(key);
            _lru.Remove(existing);
            existing.Value.Frame.Dispose();
        }

        var node = _lru.AddFirst(new Entry(key, frame));
        _entries.Add(key, node);
        while (_entries.Count > _capacity || BytesUsed > _byteBudget)
        {
            var oldest = _lru.Last!;
            _lru.RemoveLast();
            _entries.Remove(oldest.Value.Key);
            oldest.Value.Frame.Dispose();
        }
    }

    public void Clear()
    {
        ThrowIfDisposed();
        foreach (var entry in _lru) entry.Frame.Dispose();
        _lru.Clear();
        _entries.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        foreach (var entry in _lru) entry.Frame.Dispose();
        _lru.Clear();
        _entries.Clear();
        _disposed = true;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(FilmstripFrameCache));
    }
}
