using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncPlaybackWorkflowTests
{
    [STATestMethod]
    public void SessionSyncTimerUsesTheSharedPlaybackPathWithoutAHostOrView()
    {
        var host = new Host();
        using var controller = Create(host);
        using var transport = new Transport();
        using var client = new HandyApiClient("synthetic", transport, new Uri("https://example.invalid/api/"));
        using var player = new MpvSession();
        typeof(MpvSession).GetProperty(nameof(MpvSession.IsPaused))!.SetValue(player, false);
        typeof(MpvSession).GetProperty(nameof(MpvSession.Speed))!.SetValue(player, 1d);
        typeof(MpvSession).GetProperty(nameof(MpvSession.PositionSeconds))!.SetValue(player, 12.345);
        controller.Mpv = player;
        controller.ReplaceHandyClient(client);
        HandySyncTestSession.Ready(controller);
        controller.SyncTimer.Interval = 10;
        controller.SyncTimer.Start();
        PumpUntil(() => transport.Requests.Any(request => request.Path.EndsWith("/synctime")));
        controller.SyncTimer.Stop();
        var request = transport.Requests.First(request => request.Path.EndsWith("/synctime"));
        using var body = JsonDocument.Parse(request.Body!);
        Assert.AreEqual(12345L, body.RootElement.GetProperty("current_time").GetInt64());
        Assert.AreEqual(1, controller.DeviceCommandGate.CurrentCount);
        Assert.IsTrue(controller.PlaybackReady);
    }

    [STATestMethod]
    public void SessionHandlesPlayerEventsSeeksClockAndDisconnectWithoutAForm()
    {
        var pipeName = $"ssp-playback-workflow-{Guid.NewGuid():N}";
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var transport = new Transport();
        using var client = new HandyApiClient("synthetic", transport, new Uri("https://example.invalid/api/"));
        var host = new Host();
        using var controller = Create(host);
        controller.SelectScript(new Funscript(), "selected");
        var connected = pipe.WaitForConnectionAsync(timeout.Token);
        var attach = controller.AttachMpvAsync(pipeName);
        Complete(connected);
        using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
        for (var i = 0; i < 6; i++)
        {
            using var observation = JsonDocument.Parse(Complete(reader.ReadLineAsync(timeout.Token).AsTask())!);
            Assert.AreEqual("observe_property", observation.RootElement.GetProperty("command")[0].GetString());
        }
        Complete(attach);
        Complete(Observe("duration", 120d));
        Complete(Observe("time-pos", 12.345));
        PumpUntil(() => controller.State.Current.PlaybackDurationSeconds == 120d && controller.State.Current.PlaybackPositionSeconds == 12.345);
        Assert.AreEqual(120d, controller.State.Current.PlaybackDurationSeconds);
        Assert.AreEqual(12.345, controller.State.Current.PlaybackPositionSeconds);
        Assert.IsTrue(controller.State.Current.IsAttached);
        Assert.IsNull(controller.Handy, "Waveform observations must work without a device.");

        var absoluteSeek = controller.SeekVideoAbsoluteAsync(23.75);
        using (var seek = JsonDocument.Parse(Complete(reader.ReadLineAsync(timeout.Token).AsTask())!))
        {
            var command = seek.RootElement.GetProperty("command");
            Assert.AreEqual("seek", command[0].GetString());
            Assert.AreEqual(23.75, command[1].GetDouble());
            Assert.AreEqual("absolute+exact", command[2].GetString());
        }
        Complete(absoluteSeek);

        controller.ReplaceHandyClient(client);
        HandySyncTestSession.Ready(controller);
        controller.ClockOffsetMs = 7000;
        var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + controller.ClockOffsetMs;
        Complete(Observe("speed", 1d));
        // Wait for the speed callback's stop before sending a resume notification.
        PumpUntil(() => host.Logs.Contains("Playback paused; device stopped."));
        Complete(Observe("pause", false));
        PumpUntil(() => host.Logs.Contains("Playback resumed; device started."));
        Complete(controller.SynchronizePlaybackAsync());
        var after = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + controller.ClockOffsetMs;
        foreach (var request in transport.Requests.Where(request => request.Path.EndsWith("/play") || request.Path.EndsWith("/synctime")))
        {
            using var body = JsonDocument.Parse(request.Body!);
            var timeField = request.Path.EndsWith("/play") ? "start_time" : "current_time";
            Assert.AreEqual(12345L, body.RootElement.GetProperty(timeField).GetInt64());
            var serverTime = body.RootElement.GetProperty("server_time").GetInt64();
            Assert.IsTrue(serverTime >= before && serverTime <= after, "Session clock offset must reach HSSP timestamps.");
        }
        Assert.AreEqual(1, transport.Requests.Count(request => request.Path.EndsWith("/play")));
        Assert.AreEqual(1, transport.Requests.Count(request => request.Path.EndsWith("/synctime")));

        writer.Dispose();
        reader.Dispose();
        pipe.Dispose();
        PumpUntil(() => controller.Mpv is null && controller.State.Current.CanAttach);
        Assert.IsFalse(controller.State.Current.IsAttached);
        Assert.IsTrue(controller.PlaybackReady, "Detach must retain a correctly installed device script.");
        Assert.AreEqual(0d, controller.State.Current.PlaybackDurationSeconds);
        Assert.AreEqual(2, transport.Requests.Count(request => request.Path.EndsWith("/stop")),
            "The session must stop the device on speed confirmation and again on player disconnect.");
        Assert.IsFalse(transport.Requests.Any(request => request.Path.EndsWith("/setup")), "Cached installation must not repeat setup.");
        Assert.AreEqual(1, controller.DeviceCommandGate.CurrentCount);
        Assert.AreEqual(1, controller.SessionTransitionGate.CurrentCount);

        Task Observe(string name, object value) => writer.WriteLineAsync(JsonSerializer.Serialize(new
        { @event = "property-change", name, data = value }));
    }

    [DataTestMethod]
    [DataRow("current")]
    [DataRow("replacement")]
    [DataRow("closing")]
    public void DelayedAbsoluteSeekFailureIsReportedOnlyForTheCurrentLivePlayer(string completion) => Task.Run(async () =>
    {
        var host = new Host();
        using var controller = Create(host);
        using var original = new MpvSession();
        using var replacement = new MpvSession();
        controller.Mpv = original;
        var gate = (SemaphoreSlim)typeof(MpvSession).GetField("_writeGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(original)!;
        await gate.WaitAsync();
        Task seek;
        try
        {
            seek = controller.SeekVideoAbsoluteAsync(12.5);
            Assert.IsFalse(seek.IsCompleted);
            if (completion == "replacement") controller.Mpv = replacement;
            if (completion == "closing") controller.IsClosing = true;
        }
        finally { gate.Release(); }
        await seek.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(completion == "current" ? 1 : 0, host.Logs.Count);
        if (completion == "current")
            Assert.AreEqual("Could not seek mpv video; check that the player is still attached.", host.Logs.Single());
    }).GetAwaiter().GetResult();

    private static HandySyncSessionController Create(Host host) => new(host, new(),
        _ => throw new AssertFailedException("No client factory expected."));

    private static T Complete<T>(Task<T> task)
    {
        Complete((Task)task);
        return task.GetAwaiter().GetResult();
    }

    private static void Complete(Task task)
    {
        PumpUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private static void PumpUntil(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(5))
        { Application.DoEvents(); Thread.Sleep(5); }
        Assert.IsTrue(condition(), "Timed out waiting for the controlled player scenario.");
    }

    private sealed class Host : IHandySyncSessionHost
    {
        public AppSettings Settings { get; } = new();
        public ConcurrentQueue<string> Logs { get; } = new();
        public void Log(string message) => Logs.Enqueue(message);
    }

    private sealed class Transport : HttpMessageHandler
    {
        public ConcurrentQueue<(string Path, string? Body)> Requests { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Enqueue((request.RequestUri!.AbsolutePath,
                request.Content is null ? null : await request.Content.ReadAsStringAsync(token)));
            return new(HttpStatusCode.OK) { Content = new StringContent("{\"result\":{}}") };
        }
    }
}
