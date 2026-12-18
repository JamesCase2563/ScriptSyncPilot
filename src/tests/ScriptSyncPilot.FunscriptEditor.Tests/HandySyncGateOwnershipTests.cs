using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncGateOwnershipTests
{
    [TestMethod]
    public void QueuedAttachSupersededByDetachDoesNotOpenAPlayer() => Task.Run(async () =>
    {
        var host = new Host();
        using var controller = Create(host);
        controller.SelectScript(new Funscript(), "selected");
        await controller.SessionTransitionGate.WaitAsync();
        Task attach;
        Task detach;
        try
        {
            attach = controller.AttachMpvAsync("unused-pipe");
            detach = controller.DetachMpvAsync();
            Assert.IsFalse(attach.IsCompleted || detach.IsCompleted);
        }
        finally { controller.SessionTransitionGate.Release(); }
        await Task.WhenAll(attach, detach).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.IsNull(controller.Mpv);
        Assert.IsTrue(controller.State.Current.CanAttach);
        Assert.IsFalse(host.Logs.Any());
        Assert.AreEqual(1, controller.SessionTransitionGate.CurrentCount);
        Assert.AreEqual(1, controller.DeviceCommandGate.CurrentCount);
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow("attach")]
    [DataRow("detach")]
    public void QueuedTransitionDoesNoWorkAfterLifecycleCancellation(string operation) => Task.Run(async () =>
    {
        var host = new Host();
        using var controller = Create(host);
        using var original = new MpvSession();
        controller.SelectScript(new Funscript(), "selected");
        if (operation == "detach")
        {
            controller.Mpv = original;
            controller.SetAttachmentObserved(true);
        }
        await controller.SessionTransitionGate.WaitAsync();
        Task transition;
        try
        {
            transition = operation == "attach" ? controller.AttachMpvAsync("unused-pipe") : controller.DetachMpvAsync();
            Assert.IsFalse(transition.IsCompleted);
            controller.IsClosing = true;
            controller.LifetimeCts.Cancel();
        }
        finally { controller.SessionTransitionGate.Release(); }
        await transition.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreSame(operation == "attach" ? null : original, controller.Mpv,
            "Queued work must leave player creation/disposal to shutdown after lifecycle cancellation.");
        Assert.AreEqual(operation == "detach", controller.State.Current.IsAttached);
        Assert.IsFalse(host.Logs.Any());
        Assert.AreEqual("Idle", controller.State.Current.Status);
        Assert.AreEqual(1, controller.SessionTransitionGate.CurrentCount);
        Assert.AreEqual(1, controller.DeviceCommandGate.CurrentCount);
    }).GetAwaiter().GetResult();

    [DataTestMethod]
    [DataRow("prepare")]
    [DataRow("firmware")]
    [DataRow("clock")]
    [DataRow("adoption")]
    [DataRow("installation")]
    [DataRow("seek")]
    [DataRow("sync")]
    [DataRow("pause")]
    [DataRow("detach-stop")]
    public void CanceledDeviceWaitNeverReleasesAnotherOwnersPermit(string operation) => Task.Run(async () =>
    {
        using var handler = new Transport();
        using var client = new HandyApiClient("synthetic", handler, new Uri("https://example.invalid/api/"));
        using var controller = Create(new Host());
        using var player = new MpvSession();
        typeof(MpvSession).GetProperty(nameof(MpvSession.IsPaused))!.SetValue(player, false);
        typeof(MpvSession).GetProperty(nameof(MpvSession.Speed))!.SetValue(player, 1d);
        controller.Mpv = player;
        controller.ReplaceHandyClient(client);
        controller.DeviceControlsSupported = true;
        HandySyncTestSession.Ready(controller);
        await controller.DeviceCommandGate.WaitAsync();
        try
        {
            Task command = operation switch
            {
                "prepare" => controller.PrepareDeviceAsync(client),
                "firmware" => controller.ValidateFirmwareAndGateAsync(client),
                "clock" => controller.EstimateClockOffsetAsync(client),
                "adoption" => controller.ReadAndAdoptDeviceControlsAsync(client),
                "installation" => controller.EnsureCurrentScriptInstalledAsync(client),
                "seek" => controller.HandleMpvPositionChangedAsync(player, 10),
                "sync" => controller.SynchronizePlaybackAsync(),
                "pause" => controller.HandleMpvPauseChangedAsync(player),
                _ => controller.DetachMpvAsync()
            };
            Assert.IsFalse(command.IsCompleted, "The operation must actually wait for the held device gate.");
            controller.IsClosing = true;
            controller.LifetimeCts.Cancel();
            try { await command.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (OperationCanceledException) when (command.IsCanceled) { }
            Assert.AreEqual(0, controller.DeviceCommandGate.CurrentCount,
                "An unsuccessful acquisition must not release a permit owned by another operation.");
            Assert.AreEqual(1, controller.SessionTransitionGate.CurrentCount);
            Assert.AreEqual(0, handler.Requests);
        }
        finally { controller.DeviceCommandGate.Release(); }
        Assert.AreEqual(1, controller.DeviceCommandGate.CurrentCount);
    }).GetAwaiter().GetResult();

    [TestMethod]
    public void DisposalWaitsForTransitionThenDeviceOwnershipWithoutViewDelivery() => Task.Run(async () =>
    {
        using var handler = new Transport();
        using var client = new HandyApiClient("synthetic", handler, new Uri("https://example.invalid/api/"));
        using var controller = Create(new Host());
        controller.ReplaceHandyClient(client);
        await controller.SessionTransitionGate.WaitAsync();
        await controller.DeviceCommandGate.WaitAsync();
        var transitionHeld = true;
        var deviceHeld = true;
        try
        {
            controller.Dispose();
            Assert.IsFalse(controller.DisposalCompleted.IsCompleted);
            Assert.AreEqual(0, handler.Disposals);
            controller.SessionTransitionGate.Release();
            transitionHeld = false;
            // Taking the transition gate cannot complete disposal while the device permit is still held.
            Assert.IsFalse(controller.DisposalCompleted.IsCompleted);
            Assert.AreEqual(0, handler.Disposals);
            controller.DeviceCommandGate.Release();
            deviceHeld = false;
            await controller.DisposalCompleted.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.AreEqual(1, handler.Disposals);
        }
        finally
        {
            if (transitionHeld) controller.SessionTransitionGate.Release();
            if (deviceHeld) controller.DeviceCommandGate.Release();
        }
    }).GetAwaiter().GetResult();

    private static HandySyncSessionController Create(Host host) => new(host, new(), _ => throw new AssertFailedException());
    private sealed class Host : IHandySyncSessionHost
    {
        public AppSettings Settings { get; } = new();
        public List<string> Logs { get; } = [];
        public void Log(string message) => Logs.Add(message);
    }
    private sealed class Transport : HttpMessageHandler
    {
        public int Requests;
        public int Disposals;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) Interlocked.Increment(ref Disposals);
            base.Dispose(disposing);
        }
    }
}
