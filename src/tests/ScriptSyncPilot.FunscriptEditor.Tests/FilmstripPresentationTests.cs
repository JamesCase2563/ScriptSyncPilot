using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class FilmstripPresentationTests
{
    [TestMethod]
    public void Filters_CropConfiguredEyeBeforeScaling()
    {
        StringAssert.Contains(FilmstripPresentation.GetFilter("Left"), "crop=iw/2:ih:0:0");
        StringAssert.Contains(FilmstripPresentation.GetFilter("Right"), "crop=iw/2:ih:iw/2:0");
        StringAssert.Contains(FilmstripPresentation.GetFilter("Top"), "crop=iw:ih/2:0:0");
        StringAssert.Contains(FilmstripPresentation.GetFilter("Bottom"), "crop=iw:ih/2:0:ih/2");
    }

    [TestMethod]
    public void PresentationDimensions_AreFixedAndBounded()
    {
        Assert.AreEqual(130, FilmstripPresentation.Width);
        Assert.AreEqual(73, FilmstripPresentation.Height);
        StringAssert.Contains(FilmstripPresentation.GetFilter("NoSbs"), "scale=130:73");
    }

    [TestMethod]
    public void Filters_RejectUnknownPresentationMode()
    {
        Assert.ThrowsException<ArgumentException>(() => FilmstripPresentation.GetFilter("Unknown"));
    }
}
