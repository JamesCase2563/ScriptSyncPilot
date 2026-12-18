using System.Reflection;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;
using HandyForm = ScriptSyncPilot.HandySync.MainForm;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class SettingsFailurePreservationTests
{
    [STATestMethod]
    [DataRow("malformed")]
    [DataRow("undecryptable")]
    [DataRow("unreadable")]
    public void StartupLoadFailurePreventsFormCloseFromOverwritingOriginalEvenAfterEditing(string scenario)
    {
        WithDirectory(directory =>
        {
            var path = Path.Combine(directory, "settings.json");
            new AppSettings { ConnectionKey = "synthetic-original" }.Save(path);
            if (scenario == "malformed") File.WriteAllText(path, "{ invalid settings");
            var original = File.ReadAllBytes(path);
            FileStream? locked = scenario == "unreadable"
                ? new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
            SettingsException error;
            try
            {
                error = Assert.ThrowsException<SettingsException>(() =>
                    AppSettings.Load(path, scenario == "undecryptable" ? new UnavailableProtector() : null));
            }
            finally { locked?.Dispose(); }
            // Even a transient lock released after startup must not authorize overwriting fallback settings.
            var writes = 0;
            using var form = new HandyForm(new AppSettings(), _ => throw new AssertFailedException(), value =>
            {
                writes++;
                value.Save(path);
            }, _ => Assert.Fail("Skip-save must not report a save failure."), settingsLoadError: error.Message);
            form.Show();
            GetField<TextBox>(form, "_connectionKeyBox").Text = "synthetic-replacement";
            GetField<TextBox>(form, "_mpvPipeBox").Text = "edited-pipe";
            form.SessionController.SelectScript(new Funscript(), "accepted-script");
            form.SessionController.AcceptOffset(210);
            form.Close();
            PumpUntil(() => form.IsDisposed && form.SessionController.DisposalCompleted.IsCompleted);
            form.SessionController.DisposalCompleted.GetAwaiter().GetResult();
            Assert.AreEqual(0, writes);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            Assert.AreEqual(0, Directory.GetFiles(directory, "*.tmp").Length);
            Assert.IsTrue(form.SessionController.AllowClose);
        });
    }

    [STATestMethod]
    [DataRow("protection")]
    [DataRow("partial-write")]
    [DataRow("replacement-denied")]
    public void RealSaveFailurePreservesFileAndLiveSessionThenRetrySavesFreshInputs(string scenario)
    {
        WithDirectory(directory =>
        {
            var path = Path.Combine(directory, "settings.json");
            var protector = new SwitchableProtector();
            var initial = new AppSettings(protector);
            initial.AddConnectionKey("First", "synthetic-first");
            initial.AddConnectionKey("Second", "synthetic-second");
            initial.Save(path);
            var original = File.ReadAllBytes(path);
            var settings = AppSettings.Load(path, protector);
            var entries = settings.ConnectionKeys.ToArray();
            using var transport = new StopTransport();
            using var client = new HandyApiClient("synthetic-device", transport, new Uri("https://example.invalid/api/"));
            using var player = new MpvSession();
            var attempts = 0;
            var errors = 0;
            HandyForm? form = null;
            using (form = new HandyForm(settings, _ => throw new AssertFailedException(), value =>
            {
                attempts++;
                if (attempts == 1 && scenario == "partial-write")
                    value.Save(path, (stream, json) =>
                    {
                        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
                        stream.Write(bytes, 0, bytes.Length / 2);
                        throw new IOException("synthetic partial-write details");
                    });
                else value.Save(path);
            }, message =>
            {
                errors++;
                Assert.IsFalse(form!.SessionController.IsClosing);
                Assert.IsFalse(form.SessionController.LifetimeCts.IsCancellationRequested);
                Assert.AreEqual("Settings not saved; see log", form.SessionController.State.Current.Status);
                Assert.IsTrue(form.SessionController.SyncTimer.Enabled && form.SessionController.DevicePollTimer.Enabled);
                Assert.IsFalse(message.Contains("synthetic", StringComparison.Ordinal));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
                Application.DoEvents();
            }))
            {
                form.Show();
                var session = form.SessionController;
                session.ReplaceHandyClient(client);
                session.Mpv = player;
                session.SetAttachmentObserved(true);
                HandySyncTestSession.Ready(session);
                session.SyncTimer.Start();
                session.DevicePollTimer.Start();
                session.AcceptOffset(170);
                GetField<TextBox>(form, "_connectionKeyBox").Text = "synthetic-attempt";
                protector.FailProtection = scenario == "protection";
                FileStream? locked = scenario == "replacement-denied"
                    ? new(path, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
                try { form.Close(); }
                finally { locked?.Dispose(); protector.FailProtection = false; }

                Assert.AreEqual(1, attempts);
                Assert.AreEqual(1, errors);
                Assert.IsFalse(form.IsDisposed || session.IsClosing || session.AllowClose);
                Assert.IsFalse(session.LifetimeCts.IsCancellationRequested);
                Assert.AreSame(client, session.Handy);
                Assert.AreSame(player, session.Mpv);
                Assert.IsTrue(session.PlaybackReady && session.State.Current.IsAttached);
                Assert.IsTrue(session.SyncTimer.Enabled && session.DevicePollTimer.Enabled);
                Assert.AreEqual(0, transport.Events.Count);
                Assert.AreEqual(1, session.DeviceCommandGate.CurrentCount);
                CollectionAssert.AreEqual(entries, settings.ConnectionKeys.ToArray());
                CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
                Assert.AreEqual(0, Directory.GetFiles(directory, "*.tmp").Length);

                GetField<TextBox>(form, "_connectionKeyBox").Text = "  synthetic-retry  ";
                GetField<TextBox>(form, "_mpvPipeBox").Text = "retry-pipe";
                GetField<ScriptWaveformControl>(form, "_waveform").ConfigureSpeedColoring(false, SegmentSpeedScaleMode.Manual, 25, 275);
                session.AcceptOffset(230);
                session.AcceptStroke(20, 80);
                form.Close();
                PumpUntil(() => form.IsDisposed && session.DisposalCompleted.IsCompleted);
                session.DisposalCompleted.GetAwaiter().GetResult();
                Assert.AreEqual(2, attempts);
                Assert.AreEqual(1, errors);
                CollectionAssert.AreEqual(new[] { "stop", "dispose" }, transport.Events.ToArray());
                var restored = AppSettings.Load(path, protector);
                Assert.AreEqual("  synthetic-retry  ", restored.ConnectionKey);
                Assert.AreEqual("retry-pipe", restored.MpvIpcPipe);
                Assert.AreEqual(230, restored.DeviceOffsetMs);
                Assert.AreEqual(20, restored.StrokeMinPercent);
                Assert.AreEqual(80, restored.StrokeMaxPercent);
                Assert.IsFalse(restored.SpeedColoringEnabled);
                Assert.AreEqual(SegmentSpeedScaleMode.Manual, restored.SpeedScaleMode);
                Assert.AreEqual(25d, restored.ManualSpeedMinimumPpS);
                Assert.AreEqual(275d, restored.ManualSpeedMaximumPpS);
                CollectionAssert.AreEqual(entries.Select(entry => entry.Id).ToArray(), restored.ConnectionKeys.Select(entry => entry.Id).ToArray());
                Assert.AreEqual(entries[1].ProtectedValue, restored.ConnectionKeys[1].ProtectedValue);
                Assert.AreEqual(0, Directory.GetFiles(directory, "*.tmp").Length);
            }
        });
    }

    private static void PumpUntil(Func<bool> done)
    {
        var timer = Stopwatch.StartNew();
        while (!done() && timer.Elapsed < TimeSpan.FromSeconds(5)) { Application.DoEvents(); Thread.Sleep(5); }
        Assert.IsTrue(done(), "Timed out waiting for settings retry shutdown.");
    }
    private sealed class SwitchableProtector : IConnectionKeyProtector
    {
        private readonly DpapiConnectionKeyProtector _inner = new();
        public bool FailProtection;
        public string Protect(string value) => FailProtection
            ? throw new CryptographicException("synthetic protection details") : _inner.Protect(value);
        public string Unprotect(string value) => _inner.Unprotect(value);
    }
    private sealed class StopTransport : HttpMessageHandler
    {
        public List<string> Events { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.AreEqual("/api/hssp/stop", request.RequestUri!.AbsolutePath);
            Events.Add("stop");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) Events.Add("dispose");
            base.Dispose(disposing);
        }
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void PartialStagedWriteFailure_PreservesOriginalAndInMemoryEntries(bool existingFile)
    {
        WithDirectory(directory =>
        {
            var path = Path.Combine(directory, "settings.json");
            var settings = new AppSettings();
            settings.AddConnectionKey("First", "synthetic-first");
            settings.AddConnectionKey("Second", "synthetic-second");
            if (existingFile) settings.Save(path);
            var original = existingFile ? File.ReadAllBytes(path) : null;
            var entries = settings.ConnectionKeys.ToArray();
            settings.ConnectionKey = "synthetic-edited";
            settings.DeviceOffsetMs = 175;

            var error = Assert.ThrowsException<SettingsException>(() => settings.Save(path, (stream, json) =>
            {
                Assert.AreEqual(existingFile, File.Exists(path));
                if (existingFile) CollectionAssert.AreEqual(original!, File.ReadAllBytes(path));
                var bytes = System.Text.Encoding.UTF8.GetBytes(json);
                stream.Write(bytes, 0, bytes.Length / 2);
                throw new IOException("synthetic secret write details");
            }));

            Assert.IsFalse(error.ToString().Contains("synthetic", StringComparison.Ordinal));
            Assert.IsNull(error.InnerException);
            Assert.AreEqual(existingFile, File.Exists(path));
            if (existingFile) CollectionAssert.AreEqual(original!, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(entries, settings.ConnectionKeys.ToArray());
            Assert.AreEqual("synthetic-edited", settings.ConnectionKey);
            Assert.AreEqual(175, settings.DeviceOffsetMs);
            Assert.AreEqual(0, Directory.GetFiles(directory, "*.tmp").Length);

            settings.Save(path);
            var restored = AppSettings.Load(path);
            Assert.AreEqual("synthetic-edited", restored.ConnectionKey);
            Assert.AreEqual(175, restored.DeviceOffsetMs);
            Assert.AreEqual(entries[0].Id, restored.ConnectionKeys[0].Id);
            Assert.AreEqual(entries[1].ProtectedValue, restored.ConnectionKeys[1].ProtectedValue);
        });
    }

    [TestMethod]
    public void SuccessfulReplacement_LeavesOriginalVisibleUntilStagingFinishes()
    {
        WithDirectory(directory =>
        {
            var path = Path.Combine(directory, "settings.json");
            var settings = new AppSettings { ConnectionKey = "synthetic-old" };
            settings.Save(path);
            var original = File.ReadAllBytes(path);
            var originalEntry = settings.ConnectionKeys.Single();
            settings.ConnectionKey = "synthetic-new";
            settings.Save(path, (stream, json) =>
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(json);
                stream.Write(bytes, 0, bytes.Length / 2);
                stream.Flush();
                CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
                Assert.AreSame(originalEntry, settings.ConnectionKeys.Single());
                Assert.AreEqual(Path.GetFullPath(directory),
                    Path.GetDirectoryName(((FileStream)stream).Name));
                stream.Write(bytes, bytes.Length / 2, bytes.Length - bytes.Length / 2);
            });

            Assert.AreEqual("synthetic-new", AppSettings.Load(path).ConnectionKey);
            Assert.AreEqual(originalEntry.Id, settings.ConnectionKeys.Single().Id);
            Assert.AreEqual(0, Directory.GetFiles(directory, "*.tmp").Length);
        });
    }

    [TestMethod]
    public void ProtectionFailure_DoesNotCreateStagingFileOrCommitEntries()
    {
        WithDirectory(directory =>
        {
            var path = Path.Combine(directory, "settings.json");
            new AppSettings { ConnectionKey = "synthetic-original" }.Save(path);
            var original = File.ReadAllBytes(path);
            var settings = new AppSettings(new UnavailableProtector()) { ConnectionKey = "synthetic-new" };
            Assert.ThrowsException<SettingsException>(() => settings.Save(path,
                (_, _) => Assert.Fail("Writing must not start when protection fails.")));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            Assert.AreEqual(0, settings.ConnectionKeys.Count);
            Assert.AreEqual(0, Directory.GetFiles(directory, "*.tmp").Length);
        });
    }

    [TestMethod]
    public void ReplacementDenied_PreservesOriginalAndAllowsRetry()
    {
        WithDirectory(directory =>
        {
            var path = Path.Combine(directory, "settings.json");
            var settings = new AppSettings { ConnectionKey = "synthetic-original" };
            settings.Save(path);
            var original = File.ReadAllBytes(path);
            var entry = settings.ConnectionKeys.Single();
            settings.ConnectionKey = "synthetic-replacement";
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.ThrowsException<SettingsException>(() => settings.Save(path));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
                Assert.AreSame(entry, settings.ConnectionKeys.Single());
                Assert.AreEqual(0, Directory.GetFiles(directory, "*.tmp").Length);
                Assert.ThrowsException<SettingsException>(() => AppSettings.Load(path, new UnavailableProtector()));
            }
            settings.Save(path);
            Assert.AreEqual("synthetic-replacement", AppSettings.Load(path).ConnectionKey);
        });
    }

    [TestMethod]
    public void UnavailableKeyOrCorruptedSettings_NeverModifySourceFile()
    {
        WithDirectory(directory =>
        {
            var path = Path.Combine(directory, "settings.json");
            new AppSettings { ConnectionKey = "synthetic-key" }.Save(path);
            var original = File.ReadAllBytes(path);
            var error = Assert.ThrowsException<SettingsException>(
                () => AppSettings.Load(path, new UnavailableProtector()));
            Assert.IsFalse(error.ToString().Contains("synthetic", StringComparison.Ordinal));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));

            File.WriteAllText(path, """{"ConnectionKeys":[{"Id":"invalid","ProtectedValue":"synthetic-secret"}]}""");
            var corrupt = File.ReadAllBytes(path);
            var invalid = Assert.ThrowsException<SettingsException>(() => AppSettings.Load(path));
            Assert.IsFalse(invalid.ToString().Contains("synthetic-secret", StringComparison.Ordinal));
            CollectionAssert.AreEqual(corrupt, File.ReadAllBytes(path));
        });
    }

    [TestMethod]
    public void UnreadableFile_IsExplicitAndNotReplacedWithDefaults()
    {
        WithDirectory(directory =>
        {
            var path = Path.Combine(directory, "settings.json");
            new AppSettings().Save(path);
            var original = File.ReadAllBytes(path);
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.ThrowsException<SettingsException>(() => AppSettings.Load(path));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
        });
    }

    [STATestMethod]
    public void FormSaveFailure_CancelsClosingAndAllowsRetryWithoutStartingShutdown()
    {
        var errors = new List<string>();
        var saves = 0;
        Action<string> showError = errors.Add;
        using var form = new ScriptSyncPilot.HandySync.MainForm(new AppSettings(),
            _ => throw new AssertFailedException("No client expected."),
            _ =>
            {
                saves++;
                throw new SettingsException("Synthetic safe save failure.");
            }, message => showError(message));
        _ = form.Handle;
        showError = message =>
        {
            Assert.IsFalse(form.SessionController.IsClosing,
                "Closing must be cancelled before the error dialog can pump messages.");
            Assert.IsFalse(form.SessionController.LifetimeCts.IsCancellationRequested);
            Assert.AreEqual("Settings not saved; see log", form.SessionController.State.Current.Status,
                "The close workflow must commit status before invoking error presentation.");
            errors.Add(message);
            Application.DoEvents();
        };

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var args = new FormClosingEventArgs(CloseReason.UserClosing, false);
            typeof(Form).GetMethod("OnFormClosing", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(form, [args]);

            Assert.IsTrue(args.Cancel);
            Assert.IsFalse(form.IsDisposed);
            Assert.AreEqual(attempt, saves);
            Assert.AreEqual(attempt, errors.Count);
            Assert.IsFalse(form.SessionController.IsClosing);
            Assert.IsFalse(form.SessionController.LifetimeCts.IsCancellationRequested);
        }
    }

    private static T GetField<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static void WithDirectory(Action<string> test)
    {
        var directory = Path.Combine(Path.GetTempPath(), "ScriptSyncPilot-failure-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { test(directory); }
        finally
        {
            foreach (var file in Directory.GetFiles(directory)) File.Delete(file);
            Directory.Delete(directory);
        }
    }

    private sealed class UnavailableProtector : IConnectionKeyProtector
    {
        public string Protect(string connectionKey) =>
            throw new CryptographicException("synthetic unavailable protection details");
        public string Unprotect(string protectedValue) =>
            throw new CryptographicException("synthetic unavailable decryption details");
    }
}
