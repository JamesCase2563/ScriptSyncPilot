using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[STATestClass]
[DoNotParallelize]
public sealed class FilmstripControlTests
{
    [TestMethod]
    public void Layout_UsesDedicatedRowAndDoesNotTakeKeyboardFocus()
    {
        using var control = new FilmstripControl();

        Assert.AreEqual(FilmstripControl.DefaultHeight, control.Height);
        Assert.AreEqual(DockStyle.Bottom, control.Dock);
        Assert.IsFalse(control.TabStop);
    }

    [TestMethod]
    public void Viewport_StoresTimelineTransformWithoutRounding()
    {
        using var control = new FilmstripControl();

        control.UpdateViewport(-1.25, 137.5, 42.75);

        Assert.AreEqual(-1.25, control.ViewStartSeconds, 0.000001);
        Assert.AreEqual(137.5, control.PixelsPerSecond, 0.000001);
        Assert.AreEqual(42.75, control.DurationSeconds, 0.000001);
    }

    [TestMethod]
    public void Rendering_AcceptsLoadingUnavailableAndFailedStates()
    {
        using var control = new FilmstripControl { Size = new Size(640, FilmstripControl.DefaultHeight) };
        control.UpdateViewport(0, 100, 6);
        control.SetFrameState(1, FilmstripFrameVisualState.Loading);
        control.SetFrameState(2, FilmstripFrameVisualState.Failed);
        control.SetUnavailable(true);

        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, control.ClientRectangle);

        Assert.AreEqual(2, control.TrackedStateCount);
    }

    [TestMethod]
    public void StateRetention_IsBoundedForLongMedia()
    {
        using var control = new FilmstripControl { Size = new Size(640, FilmstripControl.DefaultHeight) };
        control.UpdateViewport(500, 100, 10_000);
        for (var timestamp = 0; timestamp < 2_000; timestamp++)
            control.SetFrameState(timestamp, FilmstripFrameVisualState.Ready);

        Assert.IsTrue(control.TrackedStateCount <= 1024);
    }

    [TestMethod]
    public void Rendering_PaintsFractionalTimestampLeaseAtExactTimelinePosition()
    {
        using var control = new FilmstripControl { Size = new Size(640, FilmstripControl.DefaultHeight) };
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        using var cache = new FilmstripFrameCache(2);
        using var image = new Bitmap(130, 73);
        using (var graphics = Graphics.FromImage(image))
            graphics.Clear(Color.Red);
        var frame = new FilmstripFrame(1.3, image, source);
        var key = FilmstripCacheKey.Create(source, 1.3, 1.3, "NoSbs");
        cache.Put(key, frame);
        Assert.IsTrue(cache.TryAcquire(key, out var lease));

        control.ResetSource(source);
        control.SetLoadingStates([key]);
        control.SetFrameLease(key, lease!);
        control.SetFrameState(key.TimestampMilliseconds / 1000.0, FilmstripFrameVisualState.Ready);
        control.UpdateViewport(1.0, 100, 10);

        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, control.ClientRectangle);

        var pixel = bitmap.GetPixel(30, control.ClientSize.Height / 2);
        Assert.AreEqual(Color.Red.ToArgb(), pixel.ToArgb());
    }

    [TestMethod]
    public void LoadingStates_AreBoundedWithoutDistanceSorting()
    {
        using var control = new FilmstripControl();
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        control.SetLoadingStates(Enumerable.Range(0, 200)
            .Select(index => FilmstripCacheKey.Create(source, index, 1, "NoSbs")));

        Assert.AreEqual(FilmstripFrameRequestPlanner.MaximumFallbackRequests, control.TrackedStateCount);
    }

    [TestMethod]
    public void LoadingStates_ReplaceObsoleteViewportPlaceholders()
    {
        using var control = new FilmstripControl { Size = new Size(640, FilmstripControl.DefaultHeight) };
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        control.UpdateViewport(0, 10, 100);
        var oldKey = FilmstripCacheKey.Create(source, 1, 1, "NoSbs");
        var currentKey = FilmstripCacheKey.Create(source, 20, 1, "NoSbs");

        control.SetLoadingStates([oldKey]);
        control.SetLoadingStates([currentKey]);

        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, control.ClientRectangle);

        Assert.AreEqual(Color.FromArgb(24, 24, 24).ToArgb(), bitmap.GetPixel(5, 10).ToArgb());
        Assert.AreEqual(Color.FromArgb(45, 45, 45).ToArgb(), bitmap.GetPixel(210, 10).ToArgb());
    }

    [TestMethod]
    public void PublishFailure_UpdatesOnlyTheActiveSourcePlaceholder()
    {
        using var control = new FilmstripControl { Size = new Size(640, FilmstripControl.DefaultHeight) };
        control.UpdateViewport(0, 100, 10);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var replacement = new FilmstripSourceIdentity("movie.mkv", 2);
        var key = FilmstripCacheKey.Create(source, 1.3, 1.3, "NoSbs");
        control.ResetSource(source);
        control.SetLoadingStates([key]);

        control.PublishFailure(key);

        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, control.ClientRectangle);
        Assert.AreEqual(Color.FromArgb(78, 45, 45).ToArgb(), bitmap.GetPixel(66, 8).ToArgb());

        var replacementKey = FilmstripCacheKey.Create(replacement, 1.3, 1.3, "NoSbs");
        control.ResetSource(replacement);
        control.SetLoadingStates([replacementKey]);
        control.PublishFailure(key);
        control.DrawToBitmap(bitmap, control.ClientRectangle);

        Assert.AreEqual(Color.FromArgb(45, 45, 45).ToArgb(), bitmap.GetPixel(66, 8).ToArgb());
    }

    [TestMethod]
    public void PublishLease_RejectsStaleRangeResultAndDisposesLease()
    {
        using var control = new FilmstripControl();
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        using var cache = new FilmstripFrameCache(2);
        var key = FilmstripCacheKey.Create(source, 1, 1.3, "NoSbs");
        cache.Put(key, new FilmstripFrame(1, new Bitmap(130, 73), source));
        Assert.IsTrue(cache.TryAcquire(key, out var lease));
        control.ResetSource(source);

        control.PublishLease(key, lease!, FilmstripFrameVisualState.Ready, () => false);

        Assert.AreEqual(0, control.TrackedFrameCount);
        cache.Clear();
        Assert.IsTrue(lease!.Frame.IsDisposed);
    }

    [TestMethod]
    public void PublishLease_RejectsStaleMediaResultAndDisposesLease()
    {
        using var control = new FilmstripControl();
        var oldSource = new FilmstripSourceIdentity("old.mkv", 1);
        var currentSource = new FilmstripSourceIdentity("new.mkv", 2);
        using var cache = new FilmstripFrameCache(2);
        var key = FilmstripCacheKey.Create(oldSource, 1, 1.3, "NoSbs");
        cache.Put(key, new FilmstripFrame(1, new Bitmap(130, 73), oldSource));
        Assert.IsTrue(cache.TryAcquire(key, out var lease));
        control.ResetSource(currentSource);

        control.PublishLease(key, lease!, FilmstripFrameVisualState.Ready);

        Assert.AreEqual(0, control.TrackedFrameCount);
        cache.Clear();
        Assert.IsTrue(lease!.Frame.IsDisposed);
    }

    [TestMethod]
    public void Selection_IsSeparateFromScriptEditingState()
    {
        using var control = new FilmstripControl { Size = new Size(640, FilmstripControl.DefaultHeight) };
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        using var cache = new FilmstripFrameCache(2);
        var frame = new FilmstripFrame(2.6, new Bitmap(130, 73), source);
        var key = FilmstripCacheKey.Create(source, 2.6, 1.3, "NoSbs");
        cache.Put(key, frame);
        Assert.IsTrue(cache.TryAcquire(key, out var lease));
        control.ResetSource(source);
        control.SetFrameLease(key, lease!);
        control.UpdateViewport(0, 100, 10);

        double? selected = null;
        control.FrameSelected += timestamp => selected = timestamp;
        typeof(Control).GetMethod("OnMouseDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(control, [new MouseEventArgs(MouseButtons.Left, 1, 260, 40, 0)]);

        Assert.IsNotNull(selected);
        Assert.AreEqual(2.6, selected.Value, 0.000001);
        Assert.IsNotNull(control.SelectedTimestampSeconds);
        Assert.AreEqual(2.6, control.SelectedTimestampSeconds.Value, 0.000001);
    }

    [TestMethod]
    public void Selection_HitTestsVisibleTileAndIgnoresBlankSpace()
    {
        using var control = new FilmstripControl { Size = new Size(640, FilmstripControl.DefaultHeight) };
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        using var cache = new FilmstripFrameCache(4);
        control.ResetSource(source);
        control.UpdateViewport(0, 100, 10);

        foreach (var timestamp in new[] { 2.6, 3.9 })
        {
            var key = FilmstripCacheKey.Create(source, timestamp, 1.3, "NoSbs");
            cache.Put(key, new FilmstripFrame(timestamp, new Bitmap(130, 73), source));
            Assert.IsTrue(cache.TryAcquire(key, out var lease));
            control.SetFrameLease(key, lease!);
        }

        var selectedTimestamps = new List<double>();
        control.FrameSelected += selectedTimestamps.Add;
        var mouseDown = typeof(Control).GetMethod(
            "OnMouseDown",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        mouseDown.Invoke(control, [new MouseEventArgs(MouseButtons.Left, 1, 325, 40, 0)]);
        CollectionAssert.AreEqual(new[] { 3.9 }, selectedTimestamps,
            "The tile at the cursor should be selected even when its timestamp is tied with a neighbor.");

        mouseDown.Invoke(control, [new MouseEventArgs(MouseButtons.Left, 1, 500, 40, 0)]);
        Assert.AreEqual(1, selectedTimestamps.Count, "Blank space must not select an arbitrary cached thumbnail.");
    }

    [TestMethod]
    public void ZoomingOut_ClearsFramesFromDenserPreviousGrid()
    {
        using var control = new FilmstripControl { Size = new Size(640, FilmstripControl.DefaultHeight) };
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        using var cache = new FilmstripFrameCache(4);
        control.ResetSource(source);
        control.UpdateViewport(0, 520, 10);

        foreach (var timestamp in new[] { 2.0, 2.25, 2.5 })
        {
            var key = FilmstripCacheKey.Create(source, timestamp, 0.25, "NoSbs");
            cache.Put(key, new FilmstripFrame(timestamp, new Bitmap(130, 73), source));
            Assert.IsTrue(cache.TryAcquire(key, out var lease));
            control.SetFrameLease(key, lease!);
        }

        control.UpdateViewport(0, 260, 10);

        Assert.AreEqual(0, control.TrackedFrameCount,
            "Frames sampled for a denser zoom level must not remain visible where they would overlap.");
    }

    [TestMethod]
    public void LoadingStates_RemoveFramesOutsideCurrentSamplingGrid()
    {
        using var control = new FilmstripControl { Size = new Size(640, FilmstripControl.DefaultHeight) };
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        using var cache = new FilmstripFrameCache(4);
        control.ResetSource(source);
        control.UpdateViewport(0, 520, 10);

        foreach (var timestamp in new[] { 2.0, 2.25 })
        {
            var key = FilmstripCacheKey.Create(source, timestamp, 0.25, "NoSbs");
            cache.Put(key, new FilmstripFrame(timestamp, new Bitmap(130, 73), source));
            Assert.IsTrue(cache.TryAcquire(key, out var lease));
            control.SetFrameLease(key, lease!);
        }

        control.UpdateViewport(0, 650, 10);
        var currentKeys = new[] { 2.0, 2.2 }
            .Select(timestamp => FilmstripCacheKey.Create(source, timestamp, 0.2, "NoSbs"));
        control.SetLoadingStates(currentKeys);

        Assert.AreEqual(1, control.TrackedFrameCount,
            "Only frames that belong to the current viewport sampling grid should be displayed.");
    }
}
