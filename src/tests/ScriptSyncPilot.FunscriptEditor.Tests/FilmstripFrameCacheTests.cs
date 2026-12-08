using System.Collections.Concurrent;
using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class FilmstripFrameCacheTests
{
    [TestMethod]
    public void Key_NormalizesTimestampToSampleInterval()
    {
        var source = new FilmstripSourceIdentity("movie.mkv", 3);
        var key = FilmstripCacheKey.Create(source, 1.24, 0.5, "NoSbs");

        Assert.AreEqual(1000L, key.TimestampMilliseconds);
        Assert.AreEqual(500L, key.SampleIntervalMilliseconds);
        Assert.AreEqual(source, key.Source);
    }

    [TestMethod]
    public void Cache_EvictsLeastRecentlyUsedFrameAndDisposesIt()
    {
        using var cache = new FilmstripFrameCache(2);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var first = CreateFrame(source, 0);
        var second = CreateFrame(source, 1);
        var third = CreateFrame(source, 2);
        var firstBitmap = first.Image;
        var firstKey = Key(source, 0);
        cache.Put(firstKey, first);
        cache.Put(Key(source, 1), second);
        Assert.IsTrue(cache.TryGet(firstKey, out _));
        cache.Put(Key(source, 2), third);

        Assert.AreEqual(2, cache.Count);
        Assert.IsFalse(cache.TryGet(Key(source, 1), out _));
        Assert.IsTrue(second.IsDisposed, "Evicted frames must release their bitmap ownership.");
        Assert.IsTrue(firstBitmap.Width > 0, "The recently used frame should remain owned by the cache.");
    }

    [TestMethod]
    public void Cache_HitReturnsTheOwnedFrameAndRefreshesLruOrder()
    {
        using var cache = new FilmstripFrameCache(2);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var first = CreateFrame(source, 0);
        var second = CreateFrame(source, 1);
        var third = CreateFrame(source, 2);
        var firstKey = Key(source, 0);

        cache.Put(firstKey, first);
        cache.Put(Key(source, 1), second);

        Assert.IsTrue(cache.TryGet(firstKey, out var hit));
        Assert.AreSame(first, hit);
        cache.Put(Key(source, 2), third);

        Assert.IsTrue(second.IsDisposed, "The cache hit should refresh the first frame's LRU position.");
        Assert.IsTrue(first.IsDisposed == false);
    }

    [TestMethod]
    public void Cache_ReplacingKeyDisposesOldFrameAndReturnsNewestFrame()
    {
        using var cache = new FilmstripFrameCache(1);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var key = Key(source, 0);
        var replacement = CreateFrame(source, 0);
        var original = CreateFrame(source, 0);
        cache.Put(key, original);
        cache.Put(key, replacement);

        Assert.IsTrue(cache.TryGet(key, out var actual));
        Assert.AreSame(replacement, actual);
        Assert.IsTrue(original.IsDisposed);
        Assert.IsFalse(replacement.IsDisposed);

        cache.Clear();
        Assert.IsTrue(replacement.IsDisposed);
    }

    [TestMethod]
    public void Cache_DisposeIsIdempotentAndRejectsFurtherUse()
    {
        using var cache = new FilmstripFrameCache(1);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        cache.Put(Key(source, 0), CreateFrame(source, 0));
        cache.Dispose();
        cache.Dispose();

        Assert.ThrowsException<ObjectDisposedException>(() => cache.Clear());
    }

    [TestMethod]
    public void Cache_EvictsByByteBudgetBeforeEntryCount()
    {
        using var cache = new FilmstripFrameCache(capacity: 10, byteBudget: 32);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var first = CreateFrame(source, 0);
        var second = CreateFrame(source, 1);

        cache.Put(Key(source, 0), first);
        cache.Put(Key(source, 1), second);

        Assert.AreEqual(1, cache.Count);
        Assert.IsTrue(first.IsDisposed);
        Assert.IsFalse(second.IsDisposed);
        Assert.IsTrue(cache.BytesUsed <= 32);
    }

    [TestMethod]
    public void Cache_LeaseDefersBitmapDisposalUntilReleased()
    {
        using var cache = new FilmstripFrameCache(1);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var first = CreateFrame(source, 0);
        Assert.IsTrue(cache.PutAndAcquire(Key(source, 0), first, out var lease));
        cache.Put(Key(source, 1), CreateFrame(source, 1));

        Assert.IsFalse(first.IsDisposed);
        lease!.Dispose();
        Assert.IsTrue(first.IsDisposed);
    }

    [TestMethod]
    public void Cache_ConcurrentReadsAndWritesRemainConsistent()
    {
        const int workerCount = 4;
        const int iterationsPerWorker = 200;
        using var cache = new FilmstripFrameCache(workerCount);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        // Reuse preloaded entries so this test stresses cache synchronization
        // without constructing or disposing GDI+ bitmaps on worker threads.
        var frames = Enumerable.Range(0, workerCount)
            .Select(index => CreateFrame(source, index))
            .ToArray();
        var keys = Enumerable.Range(0, workerCount)
            .Select(index => Key(source, index))
            .ToArray();
        for (var index = 0; index < workerCount; index++)
            cache.Put(keys[index], frames[index]);

        var failures = new ConcurrentQueue<Exception>();
        using var start = new ManualResetEventSlim(false);
        var workers = Enumerable.Range(0, workerCount).Select(worker =>
        {
            var thread = new Thread(() =>
            {
                start.Wait();
                try
                {
                    for (var index = 0; index < iterationsPerWorker; index++)
                    {
                        var entry = (worker + index) % workerCount;
                        cache.Put(keys[entry], frames[entry]);
                        cache.TryGet(keys[entry], out _);
                    }
                }
                catch (Exception exception)
                {
                    failures.Enqueue(exception);
                }
            })
            {
                IsBackground = true,
            };
            thread.Start();
            return thread;
        }).ToArray();
        start.Set();
        foreach (var worker in workers) worker.Join();

        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
        Assert.AreEqual(workerCount, cache.Count);
    }

    private static FilmstripFrame CreateFrame(FilmstripSourceIdentity source, double timestamp) =>
        new(timestamp, new Bitmap(4, 2), source);

    private static FilmstripCacheKey Key(FilmstripSourceIdentity source, int timestamp) =>
        FilmstripCacheKey.Create(source, timestamp, 0, "NoSbs");
}
