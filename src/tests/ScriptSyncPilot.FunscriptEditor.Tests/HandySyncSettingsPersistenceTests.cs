using System.Reflection;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;
using HandyForm = ScriptSyncPilot.HandySync.MainForm;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncSettingsPersistenceTests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AdapterCombinesExplicitInputsAndAcceptedStateWithoutReplacingProtectedSettings(bool hasScript)
    {
        var protector = new Protector();
        var settings = new AppSettings(protector) { LastScriptPath = "missing-saved-script", DeviceOffsetMs = -500 };
        var firstId = settings.AddConnectionKey("First", "synthetic-original");
        var secondId = settings.AddConnectionKey("Second", "synthetic-secondary");
        var protectedEntries = settings.ConnectionKeys.ToArray();
        var writes = 0;
        string? saved = null;
        var adapter = new HandySyncSettingsPersistence(settings, value =>
        {
            Assert.AreSame(settings, value);
            writes++;
            saved = value.Serialize();
        });
        var state = State() with { HasScript = hasScript, ScriptPath = "accepted-script" };
        adapter.Prepare(state, Preferences(), "  synthetic-edited  ", "  edited-pipe  ");
        Assert.AreEqual(0, writes);
        Assert.AreEqual(2, protector.ProtectionCalls, "Preparation must retain the existing protected entries/protector.");
        CollectionAssert.AreEqual(protectedEntries, settings.ConnectionKeys.ToArray());
        adapter.Save();
        Assert.AreEqual(1, writes);
        Assert.IsNotNull(saved);
        Assert.IsFalse(saved.Contains("synthetic-edited", StringComparison.Ordinal));
        var restored = AppSettings.Deserialize(saved, protector: protector);
        Assert.AreEqual("  synthetic-edited  ", restored.GetFirstConnectionKey());
        Assert.AreEqual("  edited-pipe  ", restored.MpvIpcPipe);
        Assert.AreEqual(hasScript ? "accepted-script" : "missing-saved-script", restored.LastScriptPath);
        Assert.AreEqual(170, restored.DeviceOffsetMs);
        Assert.AreEqual(25, restored.StrokeMinPercent);
        Assert.AreEqual(75, restored.StrokeMaxPercent);
        Assert.AreEqual(-12, restored.MinimalWindowX);
        Assert.AreEqual(34, restored.MinimalWindowY);
        Assert.IsFalse(restored.SpeedColoringEnabled);
        Assert.AreEqual(SegmentSpeedScaleMode.Manual, restored.SpeedScaleMode);
        Assert.AreEqual(12d, restored.ManualSpeedMinimumPpS);
        Assert.AreEqual(345d, restored.ManualSpeedMaximumPpS);
        CollectionAssert.AreEqual(new[] { firstId, secondId }, restored.ConnectionKeys.Select(entry => entry.Id).ToArray());
        Assert.AreEqual(protectedEntries[1].Label, restored.ConnectionKeys[1].Label);
        Assert.AreEqual(protectedEntries[1].Version, restored.ConnectionKeys[1].Version);
        Assert.AreEqual(protectedEntries[1].ProtectedValue, restored.ConnectionKeys[1].ProtectedValue);
        Assert.AreEqual("synthetic-secondary", protector.Unprotect(restored.ConnectionKeys[1].ProtectedValue));
    }

    [TestMethod]
    public void FailedSaveRetainsPreparedValuesAndRetryUsesFreshInputs()
    {
        var settings = new AppSettings();
        var writes = 0;
        var adapter = new HandySyncSettingsPersistence(settings, _ =>
        {
            if (++writes == 1) throw new SettingsException("Synthetic safe save failure.");
        });
        adapter.Prepare(State(), Preferences(), "first-key", "first-pipe");
        Assert.ThrowsException<SettingsException>(() => adapter.Save());
        Assert.AreEqual(1, writes);
        Assert.AreEqual("first-key", settings.ConnectionKey);
        Assert.AreEqual(170, settings.DeviceOffsetMs);
        adapter.Prepare(State() with { OffsetMilliseconds = 240 }, Preferences() with { MinimalWindowX = 90 }, "retry-key", "retry-pipe");
        adapter.Save();
        Assert.AreEqual(2, writes);
        Assert.AreEqual("retry-key", settings.ConnectionKey);
        Assert.AreEqual("retry-pipe", settings.MpvIpcPipe);
        Assert.AreEqual(240, settings.DeviceOffsetMs);
        Assert.AreEqual(90, settings.MinimalWindowX);
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FormGathersPreferencesAndSavesSessionValuesBeforeQueuedRendering(bool minimalActive)
    {
        using var dispatcher = new HandySyncSessionDispatcher(new UndrainedContext(), deliveryThreadId: 0);
        var settings = new AppSettings(new Protector()) { LastScriptPath = "missing-saved-script", MinimalWindowX = 1, MinimalWindowY = 2 };
        string? saved = null;
        using var main = new HandyForm(settings, _ => throw new AssertFailedException(), value =>
        {
            saved = value.Serialize();
            throw new SettingsException("Keep the form alive for inspection.");
        }, _ => { }, dispatcher: dispatcher);
        main.Show();
        main.EnterMinimalMode();
        var compact = main.MinimalView!;
        var area = Screen.FromControl(compact).WorkingArea;
        compact.Location = new(area.Left + 40, area.Top + 60);
        var location = compact.Location;
        if (!minimalActive) main.ExitMinimalMode();
        var waveform = Field<ScriptWaveformControl>(main, "_waveform");
        waveform.ConfigureSpeedColoring(false, SegmentSpeedScaleMode.Manual, 12, 345);
        Field<TextBox>(main, "_connectionKeyBox").Text = "  synthetic-edited  ";
        Field<TextBox>(main, "_mpvPipeBox").Text = "  edited-pipe  ";
        main.SessionController.SelectScript(new Funscript(), "accepted-script");
        main.SessionController.AcceptOffset(170);
        main.SessionController.AcceptStroke(25, 75);
        Assert.AreNotEqual(170, Field<DeviceSliderControl>(main, "_offsetSlider").LowerValue);
        Assert.AreNotEqual("accepted-script", Field<TextBox>(main, "_scriptPathBox").Text);
        Assert.AreEqual(1, settings.MinimalWindowX, "UI movement must remain a gathered preference until persistence preparation.");
        Assert.IsTrue(settings.SpeedColoringEnabled);

        main.Close();

        Assert.IsNotNull(saved);
        var restored = AppSettings.Deserialize(saved, protector: new Protector());
        Assert.AreEqual("accepted-script", restored.LastScriptPath);
        Assert.AreEqual(170, restored.DeviceOffsetMs);
        Assert.AreEqual(25, restored.StrokeMinPercent);
        Assert.AreEqual(75, restored.StrokeMaxPercent);
        Assert.AreEqual(location.X, restored.MinimalWindowX);
        Assert.AreEqual(location.Y, restored.MinimalWindowY);
        Assert.IsFalse(restored.SpeedColoringEnabled);
        Assert.AreEqual(SegmentSpeedScaleMode.Manual, restored.SpeedScaleMode);
        Assert.AreEqual(12d, restored.ManualSpeedMinimumPpS);
        Assert.AreEqual(345d, restored.ManualSpeedMaximumPpS);
        Assert.AreEqual("  synthetic-edited  ", restored.GetFirstConnectionKey());
        Assert.AreEqual("  edited-pipe  ", restored.MpvIpcPipe);
        Assert.IsFalse(main.IsDisposed);
        Assert.IsFalse(main.SessionController.IsClosing);
        Assert.IsFalse(main.SessionController.LifetimeCts.IsCancellationRequested);
    }

    [STATestMethod]
    public void UnopenedCompactViewRetainsSavedPosition()
    {
        var settings = new AppSettings { MinimalWindowX = -1234, MinimalWindowY = 5678 };
        var saves = 0;
        using var main = new HandyForm(settings, _ => throw new AssertFailedException(), value =>
        {
            saves++;
            Assert.AreEqual(-1234, value.MinimalWindowX);
            Assert.AreEqual(5678, value.MinimalWindowY);
            throw new SettingsException("Keep the form alive for inspection.");
        }, _ => { });
        main.Show();
        main.Close();
        Assert.AreEqual(1, saves);
        Assert.IsNull(main.MinimalView);
    }

    private static HandySyncSessionViewState State() => new(false, false, false, false, "Idle")
    { HasScript = true, ScriptPath = "accepted-script", OffsetMilliseconds = 170, StrokeMinimumPercent = 25, StrokeMaximumPercent = 75 };
    private static HandySyncUiPreferences Preferences() => new(-12, 34, false, SegmentSpeedScaleMode.Manual, 12, 345);
    private static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;
    private sealed class UndrainedContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) { }
    }
    private sealed class Protector : IConnectionKeyProtector
    {
        public int ProtectionCalls;
        public string Protect(string value) { ProtectionCalls++; return Convert.ToBase64String(Encoding.UTF8.GetBytes(value)); }
        public string Unprotect(string value) => Encoding.UTF8.GetString(Convert.FromBase64String(value));
    }
}
