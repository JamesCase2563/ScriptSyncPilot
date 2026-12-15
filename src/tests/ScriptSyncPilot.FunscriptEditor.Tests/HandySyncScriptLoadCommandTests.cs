using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncScriptLoadCommandTests
{
    [TestMethod]
    public void LoadCommandCommitsSelectionWithoutAViewBeforeReportingSuccess()
    {
        using var files = new Scripts();
        var host = new Host();
        using var controller = Create(host);
        var reported = false;
        host.OnLog = message =>
        {
            reported = true;
            Assert.AreEqual(files.First, controller.State.Current.ScriptPath);
            Assert.AreEqual(1L, controller.State.Current.ScriptVersion);
            Assert.IsTrue(controller.State.Current.HasScript);
            Assert.AreEqual("Loaded funscript with 2 actions.", message);
        };

        var result = controller.LoadScript(files.First);

        Assert.IsNotNull(result);
        Assert.AreSame(result.Script, controller.SelectedScript);
        Assert.AreEqual(files.First, result.Path);
        Assert.AreEqual(1L, result.Version);
        Assert.IsFalse(result.RequiresDeviceSetup);
        Assert.IsTrue(reported);
    }

    [DataTestMethod]
    [DataRow("missing")]
    [DataRow("empty")]
    [DataRow("malformed")]
    public void RejectedLoadPreservesSelectedScriptPathRevisionAndSnapshot(string failure)
    {
        using var files = new Scripts();
        var host = new Host();
        using var controller = Create(host);
        var first = controller.LoadScript(files.First)!;
        var before = controller.State.Current;
        host.Messages.Clear();
        if (failure == "missing") File.Delete(files.Second);
        else File.WriteAllText(files.Second, failure == "empty" ? "{\"actions\":[]}" : "not JSON");

        Assert.IsNull(controller.LoadScript(files.Second));

        Assert.AreSame(first.Script, controller.SelectedScript);
        Assert.AreSame(before, controller.State.Current);
        Assert.AreEqual(first.Path, controller.SelectedScriptPath);
        Assert.AreEqual(first.Version, controller.ScriptVersion);
        Assert.AreEqual(1, host.Messages.Count);
        Assert.AreEqual("Could not load script. Check that the file is accessible and contains valid funscript data.", host.Messages[0]);
        Assert.IsFalse(host.Messages[0].Contains(files.Second, StringComparison.Ordinal));
    }

    [DataTestMethod]
    [DataRow("closing")]
    [DataRow("disposed")]
    [DataRow("cancelled")]
    public void LifecycleRejectionRetainsSelectionWithoutReportingAFileFailure(string lifecycle)
    {
        using var files = new Scripts();
        var host = new Host();
        using var controller = Create(host);
        var first = controller.LoadScript(files.First)!;
        if (lifecycle == "closing") controller.IsClosing = true;
        else if (lifecycle == "disposed") controller.Dispose();
        else controller.LifetimeCts.Cancel();
        var before = controller.State.Current;
        host.Messages.Clear();

        Assert.IsNull(controller.LoadScript(files.Second));

        Assert.AreSame(before, controller.State.Current);
        Assert.AreSame(first.Script, controller.SelectedScript);
        Assert.AreEqual(0, host.Messages.Count);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AcceptedReplacementReportsExistingReadyDeviceAndClearsReadiness(bool ready)
    {
        using var files = new Scripts();
        var host = new Host();
        using var controller = Create(host);
        var first = controller.LoadScript(files.First)!;
        using var client = new HandyApiClient("synthetic-key");
        controller.ReplaceHandyClient(client);
        if (ready)
        {
            controller.InstalledScriptClient = client;
            controller.InstalledScriptVersion = first.Version;
            controller.CompleteDevicePreparation();
        }

        var replacement = controller.LoadScript(files.Second);

        Assert.IsNotNull(replacement);
        Assert.AreEqual(ready, replacement.RequiresDeviceSetup);
        Assert.AreEqual(first.Version + 1, replacement.Version);
        Assert.AreEqual(files.Second, controller.State.Current.ScriptPath);
        Assert.AreSame(client, controller.Handy);
        Assert.IsFalse(controller.PlaybackReady, "Selection cannot retain readiness for the previous installed revision.");
    }

    [STATestMethod]
    [DataRow("startup")]
    [DataRow("browse-adapter")]
    public void StartupAndChosenBrowsePathUseTheSessionSelectionAndExistingWaveformAdapter(string input)
    {
        using var files = new Scripts();
        using var form = new ScriptSyncPilot.HandySync.MainForm(new AppSettings { LastScriptPath = input == "startup" ? files.First : "" },
            _ => throw new AssertFailedException("No device connection expected."), _ => { });
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        if (input == "browse-adapter")
            form.GetType().GetMethod("LoadScript", flags)!.Invoke(form, [files.First]);

        Assert.AreEqual(1L, form.SessionController.ScriptVersion);
        Assert.AreEqual(files.First, form.SessionController.State.Current.ScriptPath);
        var path = (TextBox)form.GetType().GetField("_scriptPathBox", flags)!.GetValue(form)!;
        var waveform = (ScriptWaveformControl)form.GetType().GetField("_waveform", flags)!.GetValue(form)!;
        Assert.AreEqual(files.First, path.Text);
        Assert.AreSame(form.SessionController.SelectedScript, waveform.GetType().GetField("_script", flags)!.GetValue(waveform));
    }

    private static HandySyncSessionController Create(Host host) => new(host, new HandySyncSessionState(),
        () => Task.FromResult(false), () => Task.CompletedTask);

    private sealed class Scripts : IDisposable
    {
        public string First { get; } = Path.Combine(Path.GetTempPath(), $"HandySync-load-{Guid.NewGuid():N}.funscript");
        public string Second { get; } = Path.Combine(Path.GetTempPath(), $"HandySync-load-{Guid.NewGuid():N}.json");
        public Scripts()
        {
            File.WriteAllText(First, "{\"actions\":[{\"at\":0,\"pos\":10},{\"at\":1000,\"pos\":90}]}");
            File.WriteAllText(Second, "{\"actions\":[{\"at\":0,\"pos\":20},{\"at\":1000,\"pos\":80}]}");
        }
        public void Dispose() { File.Delete(First); File.Delete(Second); }
    }
    private sealed class Host : IHandySyncSessionHost
    {
        public AppSettings Settings { get; } = new();
        public Funscript? Script => null;
        public bool IsClosing => false;
        public CancellationToken LifetimeCancellation => CancellationToken.None;
        public Action<string>? OnLog { get; set; }
        public List<string> Messages { get; } = [];
        public void Post(Action callback) => throw new AssertFailedException("No form required to load a script.");
        public void Log(string message) { Messages.Add(message); OnLog?.Invoke(message); }
    }
}
