using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.HandySync;
using HandyForm = ScriptSyncPilot.HandySync.MainForm;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class FunscriptFileDropTests
{
    [STATestMethod]
    [DataRow(false, ".funscript")]
    [DataRow(true, ".JSON")]
    public void DropOnEitherHandyViewLoadsSharedScriptWithoutChangingMode(bool minimalMode, string extension)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + extension);
        try
        {
            File.WriteAllText(path, "{\"actions\":[{\"at\":0,\"pos\":10},{\"at\":1000,\"pos\":90}]}");
            using var main = CreateMain();
            main.Show();
            if (minimalMode) main.EnterMinimalMode();
            Application.DoEvents();
            var controller = main.SessionController;
            Control surface = minimalMode ? main.MinimalView! : main;
            var target = Descendants(surface).OfType<DeviceSliderControl>().First();
            Assert.IsTrue(target.AllowDrop);
            var data = new DataObject(DataFormats.FileDrop, new[] { path });
            Assert.AreEqual(DragDropEffects.Copy, RaiseDrag(target, "OnDragEnter", data).Effect);
            Assert.AreEqual(DragDropEffects.Copy, RaiseDrag(target, "OnDragOver", data).Effect);
            RaiseDrag(target, "OnDragDrop", data);
            Assert.AreEqual(2, main.SessionController.SelectedScript!.Actions.Count);
            Assert.AreEqual(1L, controller.ScriptVersion);
            Assert.AreSame(controller, main.SessionController);
            Assert.AreEqual(minimalMode, main.IsMinimalMode);
            Assert.IsTrue(Descendants(main).OfType<TextBox>().Any(box => box.Text == path));
        }
        finally { File.Delete(path); }
    }

    [STATestMethod]
    public void UnsupportedMultipleMissingAndNonFileDropsAreRejected()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".txt");
        try
        {
            File.WriteAllText(path, "not a script");
            using var main = CreateMain();
            main.Show();
            main.EnterMinimalMode();
            Application.DoEvents();
            var invalidDrops = new[]
            {
                new DataObject(DataFormats.FileDrop, new[] { path }),
                new DataObject(DataFormats.FileDrop, new[] { path, path }),
                new DataObject(DataFormats.FileDrop, new[] { path + ".funscript" }),
                new DataObject(DataFormats.FileDrop, Array.Empty<string>()),
                new DataObject(DataFormats.Text, "a script")
            };
            foreach (var data in invalidDrops)
            {
                Assert.AreEqual(DragDropEffects.None, RaiseDrag(main.MinimalView!, "OnDragEnter", data).Effect);
                RaiseDrag(main.MinimalView!, "OnDragDrop", data);
            }
            Assert.IsNull(main.SessionController.SelectedScript);
            Assert.AreEqual(0L, main.SessionController.ScriptVersion);
        }
        finally { File.Delete(path); }
    }

    [STATestMethod]
    public void InvalidScriptDropPreservesLoadedScriptAndClosingRejectsNewDrops()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".funscript");
        try
        {
            using var main = CreateMain();
            main.Show();
            Application.DoEvents();
            File.WriteAllText(path, "{\"actions\":[{\"at\":0,\"pos\":50}]}");
            var data = new DataObject(DataFormats.FileDrop, new[] { path });
            RaiseDrag(main, "OnDragDrop", data);
            var script = main.SessionController.SelectedScript;
            File.WriteAllText(path, "not JSON");
            RaiseDrag(main, "OnDragDrop", data);
            Assert.AreSame(script, main.SessionController.SelectedScript);
            Assert.AreEqual(1L, main.SessionController.ScriptVersion);
            main.SessionController.IsClosing = true;
            Assert.AreEqual(DragDropEffects.None, RaiseDrag(main, "OnDragEnter", data).Effect);
            RaiseDrag(main, "OnDragDrop", data);
            Assert.AreEqual(1L, main.SessionController.ScriptVersion);
        }
        finally { File.Delete(path); }
    }

    private static HandyForm CreateMain() => new(new AppSettings(),
        _ => throw new InvalidOperationException("Unexpected device connection"), _ => { }, _ => { });

    private static DragEventArgs RaiseDrag(Control target, string method, IDataObject data)
    {
        var args = new DragEventArgs(data, 0, 0, 0, DragDropEffects.Copy, DragDropEffects.None);
        typeof(Control).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, [args]);
        return args;
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
