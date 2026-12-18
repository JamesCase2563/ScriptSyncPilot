using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncWriteOrderingTests
{
    [DataTestMethod]
    [DataRow(false, "debounce")]
    [DataRow(true, "debounce")]
    [DataRow(false, "late-success")]
    [DataRow(true, "late-success")]
    [DataRow(false, "late-failure")]
    [DataRow(true, "late-failure")]
    public void LatestWriteOwnsValuesHealthAndConfirmation(bool stroke, string scenario) => Task.Run(async () =>
    {
        var host = new Host();
        using var transport = new Transport(stroke, scenario);
        using var client = new HandyApiClient("synthetic", transport, new Uri("https://example.invalid/api/"));
        using var controller = new HandySyncSessionController(host, new(), _ => throw new AssertFailedException());
        controller.ReplaceHandyClient(client);
        controller.DeviceControlsSupported = true;
        controller.HasDeviceSlider = true;
        var confirmed = Signal();
        host.OnLog = message =>
        {
            if (!message.StartsWith(stroke ? "Device stroke applied:" : "Device offset applied:", StringComparison.Ordinal)) return;
            Assert.AreEqual(30, Value());
            Assert.AreEqual(HandySyncValueHealth.Applied, Health());
            confirmed.TrySetResult();
        };
        try
        {
            Set(10);
            if (scenario != "debounce") await transport.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Set(20);
            Set(30);
            Assert.AreEqual(30, Value());
            Assert.AreEqual(HandySyncValueHealth.Pending, Health());
            if (scenario != "debounce")
            {
                // Let the newest debounce expire while the canceled first HTTP call ignores cancellation.
                await Task.Delay(250);
                Assert.AreEqual(1, transport.Values.Count);
                Assert.AreEqual(0, controller.DeviceCommandGate.CurrentCount);
                Assert.AreEqual(30, Value());
                Assert.AreEqual(HandySyncValueHealth.Pending, Health());
                transport.Release.TrySetResult();
            }
            await confirmed.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Until(() => controller.OffsetWriteCts is null && controller.StrokeWriteCts is null);
            CollectionAssert.AreEqual(scenario == "debounce" ? new[] { 30 } : new[] { 10, 30 }, transport.Values.ToArray());
            Assert.AreEqual(1, transport.MaximumActive, "A canceled request must retain the gate until its actual transport finishes.");
            Assert.AreEqual(30, stroke ? host.Settings.StrokeMinPercent : host.Settings.DeviceOffsetMs);
            Assert.AreEqual(HandySyncValueHealth.Applied, Health());
            Assert.AreEqual(1, host.Logs.Count);
            Assert.IsFalse(host.Logs.Any(message => message.Contains("failed", StringComparison.OrdinalIgnoreCase)));
            Assert.AreEqual(1, controller.DeviceCommandGate.CurrentCount);
            if (stroke)
            {
                Assert.AreEqual(90, controller.State.Current.StrokeMaximumPercent);
                Assert.AreEqual(30d, controller.State.Current.StrokeMinimumMm);
            }
        }
        finally { transport.Release.TrySetResult(); }

        void Set(int value)
        {
            if (stroke) controller.SetStrokeRange(value, 90);
            else controller.SetOffset(value);
        }
        int Value() => stroke ? controller.State.Current.StrokeMinimumPercent : controller.State.Current.OffsetMilliseconds;
        HandySyncValueHealth Health() => stroke ? controller.State.Current.StrokeHealth : controller.State.Current.OffsetHealth;
    }).GetAwaiter().GetResult();

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition()) await Task.Delay(5, timeout.Token);
    }
    private sealed class Host : IHandySyncSessionHost
    {
        public AppSettings Settings { get; } = new();
        public ConcurrentQueue<string> Logs { get; } = new();
        public Action<string>? OnLog { get; set; }
        public void Log(string message) { Logs.Enqueue(message); OnLog?.Invoke(message); }
    }
    private sealed class Transport(bool stroke, string scenario) : HttpMessageHandler
    {
        public ConcurrentQueue<int> Values { get; } = new();
        public TaskCompletionSource Started { get; } = Signal();
        public TaskCompletionSource Release { get; } = Signal();
        private int _active;
        public int MaximumActive;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.AreEqual(HttpMethod.Put, request.Method);
            Assert.AreEqual(stroke ? "/api/slider/stroke" : "/api/hstp/offset", request.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var value = stroke ? (int)Math.Round(body.RootElement.GetProperty("min").GetDouble() * 100)
                : body.RootElement.GetProperty("offset").GetInt32();
            Values.Enqueue(value);
            MaximumActive = Math.Max(MaximumActive, Interlocked.Increment(ref _active));
            try
            {
                if (value == 10 && scenario != "debounce")
                {
                    Started.TrySetResult();
                    await Release.Task; // Deliberately retain transport after caller cancellation.
                    if (scenario == "late-failure") throw new HttpRequestException("synthetic late write failure");
                }
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent(stroke
                        ? JsonSerializer.Serialize(new { result = new { min = value / 100d, max = 0.9, min_absolute = value, max_absolute = 90 } })
                        : "{\"result\":{}}")
                };
            }
            finally { Interlocked.Decrement(ref _active); }
        }
    }
}
