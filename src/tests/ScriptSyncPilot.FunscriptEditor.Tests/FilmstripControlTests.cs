using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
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
    public void LoadingStates_AreBoundedWithoutDistanceSorting()
    {
        using var control = new FilmstripControl();
        control.SetLoadingStates(Enumerable.Range(0, 200).Select(index => (double)index));

        Assert.AreEqual(FilmstripFrameRequestPlanner.MaximumFallbackRequests, control.TrackedStateCount);
    }

    [TestMethod]
    public void Selection_IsSeparateFromScriptEditingState()
    {
        using var control = new FilmstripControl { Size = new Size(640, FilmstripControl.DefaultHeight) };
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        using var cache = new FilmstripFrameCache(2);
        var frame = new FilmstripFrame(2.0, new Bitmap(130, 73), source);
        var key = FilmstripCacheKey.Create(source, 2, 1, "NoSbs");
        cache.Put(key, frame);
        Assert.IsTrue(cache.TryAcquire(key, out var lease));
        control.ResetSource(source);
        control.SetFrameLease(key, lease!);
        control.UpdateViewport(0, 100, 10);

        double? selected = null;
        control.FrameSelected += timestamp => selected = timestamp;
        typeof(Control).GetMethod("OnMouseDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(control, [new MouseEventArgs(MouseButtons.Left, 1, 200, 40, 0)]);

        Assert.IsNotNull(selected);
        Assert.AreEqual(2.0, selected.Value, 0.000001);
        Assert.IsNotNull(control.SelectedTimestampSeconds);
        Assert.AreEqual(2.0, control.SelectedTimestampSeconds.Value, 0.000001);
    }
}
