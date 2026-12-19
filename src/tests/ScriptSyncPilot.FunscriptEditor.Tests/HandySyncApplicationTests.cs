using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;
using HandyForm = ScriptSyncPilot.HandySync.MainForm;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncApplicationTests
{
    [TestMethod]
    public void UnusedCompositionDoesNotConstructADispatcherDuringDisposal()
    {
        var creations = 0;
        using var application = new HandySyncApplication(new AppSettings(), _ => throw new AssertFailedException(),
            _ => Assert.Fail("Disposal must not save settings."), dispatcherFactory: () =>
            {
                creations++;
                return new TrackingDispatcher();
            });
        Assert.AreEqual(0, creations, "Dispatcher creation must wait for session construction on the initialized application thread.");
        application.Dispose();
        application.Dispose();
        Assert.AreEqual(0, creations);
        Assert.IsTrue(application.DisposalCompleted.IsCompletedSuccessfully);
        Assert.ThrowsException<ObjectDisposedException>(() => application.CreateSession(_ => { }));
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RepeatedFormAndApplicationDisposalRespectDispatcherOwnership(bool owned)
    {
        var dispatcher = new TrackingDispatcher();
        var creations = 0;
        using var application = new HandySyncApplication(new AppSettings(), _ => throw new AssertFailedException(),
            _ => { }, dispatcher: owned ? null : dispatcher,
            dispatcherFactory: owned ? () => { creations++; return dispatcher; } : null);
        try
        {
            using var form = new HandyForm(application);
            var session = form.SessionController;
            Assert.ThrowsException<InvalidOperationException>(() => application.CreateSession(_ => { }));
            form.Show();
            form.EnterMinimalMode();
            form.Dispose();
            form.Dispose();
            application.Dispose();
            application.Dispose();
            Assert.IsTrue(session.DisposalCompleted.IsCompletedSuccessfully);
            Assert.AreSame(session.DisposalCompleted, application.DisposalCompleted);
            Assert.AreEqual(owned ? 1 : 0, creations);
            Assert.AreEqual(owned ? 1 : 0, dispatcher.Disposals);
            Assert.ThrowsException<ObjectDisposedException>(() => application.CreateSession(_ => { }));
            if (!owned)
            {
                var delivered = false;
                dispatcher.Notify(() => delivered = true);
                Assert.IsTrue(delivered, "An injected dispatcher remains usable by its owner.");
            }
        }
        finally { if (!owned) dispatcher.Dispose(); }
    }

    [STATestMethod]
    public void BothViewsUseTheComposedClientAndSavePath()
    {
        var dispatcher = new TrackingDispatcher();
        using var device = new DeviceTransport();
        using var hosting = new HostingTransport();
        using var client = new HandyApiClient("synthetic", device, new Uri("https://example.invalid/api/"), hosting);
        var settings = new AppSettings { ConnectionKey = "synthetic", DeviceOffsetMs = -500 };
        var factories = 0;
        var saves = 0;
        using var application = new HandySyncApplication(settings, key =>
        {
            Assert.AreEqual("synthetic", key);
            factories++;
            return client;
        }, value => { saves++; Assert.AreSame(settings, value); }, dispatcherFactory: () => dispatcher);
        using var form = new HandyForm(application);
        var session = form.SessionController;
        Assert.AreEqual(-500, session.State.Current.OffsetMilliseconds);
        form.Show();
        session.SelectScript(new Funscript(), "selected");
        var connect = session.ConnectHandyAsync("synthetic");
        PumpUntil(() => connect.IsCompleted);
        Assert.IsTrue(connect.GetAwaiter().GetResult());
        var gate = session.DeviceCommandGate;
        var timer = session.SyncTimer;
        form.EnterMinimalMode();
        form.ExitMinimalMode();
        form.EnterMinimalMode();
        Assert.AreSame(client, form.SessionController.Handy);
        Assert.AreSame(gate, form.SessionController.DeviceCommandGate);
        Assert.AreSame(timer, form.SessionController.SyncTimer);
        Assert.AreEqual(1, factories);
        form.Close();
        PumpUntil(() => form.IsDisposed && application.DisposalCompleted.IsCompleted);
        application.DisposalCompleted.GetAwaiter().GetResult();
        Assert.AreEqual(1, saves);
        Assert.AreEqual(1, device.Stops);
        Assert.AreEqual(1, device.Disposals);
        Assert.AreEqual(1, hosting.Disposals);
        Assert.AreEqual(1, dispatcher.Disposals);
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FailedFormConstructionDisposesSessionAndOnlyOwnedDispatcher(bool owned)
    {
        var protector = new SwitchableProtector();
        var settings = new AppSettings(protector);
        settings.AddConnectionKey("First", "synthetic");
        protector.Fail = true;
        var dispatcher = new TrackingDispatcher();
        using var application = new HandySyncApplication(settings, _ => throw new AssertFailedException(),
            _ => Assert.Fail("Construction must not save settings."), dispatcher: owned ? null : dispatcher,
            dispatcherFactory: owned ? () => dispatcher : null);
        try
        {
            Assert.ThrowsException<SettingsException>(() => new HandyForm(application));
            Assert.IsTrue(application.DisposalCompleted.IsCompletedSuccessfully);
            Assert.AreEqual(owned ? 1 : 0, dispatcher.Disposals);
            Assert.ThrowsException<ObjectDisposedException>(() => application.CreateSession(_ => { }));
            application.Dispose();
            Assert.AreEqual(owned ? 1 : 0, dispatcher.Disposals);
        }
        finally { if (!owned) dispatcher.Dispose(); }
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void StartupLoaderRetainsInjectionAndLoadFailureSaveProtection(bool loadFailure)
    {
        var settings = new AppSettings { DeviceOffsetMs = 175, StrokeMinPercent = 20, StrokeMaxPercent = 80 };
        var loads = 0;
        var saves = 0;
        using var application = HandySyncApplication.Load(() =>
        {
            loads++;
            return loadFailure ? throw new SettingsException("Synthetic load failure.") : settings;
        }, _ => throw new AssertFailedException(), _ => saves++);
        Assert.AreEqual(1, loads);
        if (loadFailure) Assert.AreEqual("Synthetic load failure.", application.SettingsLoadError);
        else Assert.AreSame(settings, application.Settings);
        var session = application.CreateSession(_ => { });
        Assert.AreEqual(loadFailure ? 0 : 175, session.State.Current.OffsetMilliseconds);
        var close = session.RequestCloseAsync(new(null, null, true, SegmentSpeedScaleMode.FitToScript, 0, 400), "edited", "pipe");
        PumpUntil(() => close.IsCompleted);
        Assert.IsTrue(close.GetAwaiter().GetResult().ShouldClose);
        Assert.AreEqual(loadFailure ? 0 : 1, saves);
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ApplicationDisposalDrainsAfterUiDeliveryEndsWithoutPumping(bool owned)
    {
        var dispatcher = new TrackingDispatcher();
        using var transport = new DeviceTransport();
        using var client = new HandyApiClient("synthetic", transport, new Uri("https://example.invalid/api/"));
        using var application = new HandySyncApplication(new AppSettings(), _ => throw new AssertFailedException(),
            _ => { }, dispatcher: owned ? null : dispatcher, dispatcherFactory: owned ? () => dispatcher : null);
        using var form = new HandyForm(application);
        var session = form.SessionController;
        session.ReplaceHandyClient(client);
        var gate = session.DeviceCommandGate;
        Assert.IsTrue(gate.Wait(0));
        var held = true;
        try
        {
            form.Dispose();
            Assert.IsFalse(application.DisposalCompleted.IsCompleted);
            Assert.AreEqual(0, transport.Disposals);
            Assert.AreEqual(owned ? 1 : 0, dispatcher.Disposals);
            gate.Release();
            held = false;
            Assert.IsTrue(application.DisposalCompleted.Wait(TimeSpan.FromSeconds(3)), "Final cleanup cannot require UI delivery or pumping.");
            application.DisposalCompleted.GetAwaiter().GetResult();
            Assert.AreEqual(1, transport.Disposals);
            Assert.ThrowsException<ObjectDisposedException>(() => gate.Wait(0));
            application.Dispose();
            Assert.AreEqual(owned ? 1 : 0, dispatcher.Disposals);
        }
        finally
        {
            if (held) gate.Release();
            if (!owned) dispatcher.Dispose();
        }
    }

    private static void PumpUntil(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(5)) { Application.DoEvents(); Thread.Sleep(5); }
        Assert.IsTrue(condition(), "Timed out waiting for composition lifecycle work.");
    }
    private sealed class TrackingDispatcher : IHandySyncSessionDispatcher
    {
        private readonly HandySyncSessionDispatcher _inner = new();
        public int Disposals;
        public T Invoke<T>(Func<T> commit) => _inner.Invoke(commit);
        public void Invoke(Action commit) => _inner.Invoke(commit);
        public void Notify(Action notification) => _inner.Notify(notification);
        public void Post(Action callback) => _inner.Post(callback);
        public void Dispose() { Disposals++; _inner.Dispose(); }
    }
    private sealed class SwitchableProtector : IConnectionKeyProtector
    {
        public bool Fail;
        public string Protect(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        public string Unprotect(string value) => Fail ? throw new CryptographicException("Synthetic failure.")
            : Encoding.UTF8.GetString(Convert.FromBase64String(value));
    }
    private sealed class DeviceTransport : HttpMessageHandler
    {
        public int Stops;
        public int Disposals;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/stop")) Stops++;
            var json = path switch
            {
                "/api/connected" => "{\"result\":{\"connected\":true}}",
                "/api/info" => "{\"result\":{\"fw_status\":0,\"fw_version\":\"4.3.0\"}}",
                "/api/servertime" => $"{{\"server_time\":{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}}}",
                "/api/capabilities" => "{\"result\":{\"slider\":0}}",
                "/api/hstp/offset" => "{\"result\":{\"offset\":140}}",
                _ => "{\"result\":{}}"
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
        protected override void Dispose(bool disposing) { if (disposing) Disposals++; base.Dispose(disposing); }
    }
    private sealed class HostingTransport : HttpMessageHandler
    {
        public int Disposals;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"url\":\"https://example.invalid/script.csv\"}") });
        protected override void Dispose(bool disposing) { if (disposing) Disposals++; base.Dispose(disposing); }
    }
}
