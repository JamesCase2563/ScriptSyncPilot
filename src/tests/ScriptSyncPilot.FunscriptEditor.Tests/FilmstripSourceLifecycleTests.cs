using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class FilmstripSourceLifecycleTests
{
    [TestMethod]
    public void ActivateAndReset_TrackOnlyTheCurrentMediaGeneration()
    {
        var lifecycle = new FilmstripSourceLifecycle();
        var firstSource = new FilmstripSourceIdentity("movie.mkv", 1);
        var replacement = new FilmstripSourceIdentity("movie.mkv", 2);

        Assert.IsTrue(lifecycle.Activate(firstSource));
        Assert.IsFalse(lifecycle.Activate(new FilmstripSourceIdentity("movie.mkv", 1)));
        Assert.IsTrue(lifecycle.IsCurrent(firstSource));

        Assert.IsTrue(lifecycle.Activate(replacement));
        Assert.IsFalse(lifecycle.IsCurrent(firstSource));
        Assert.IsTrue(lifecycle.IsCurrent(replacement));

        lifecycle.Reset();
        Assert.IsFalse(lifecycle.IsCurrent(replacement));
    }
}
