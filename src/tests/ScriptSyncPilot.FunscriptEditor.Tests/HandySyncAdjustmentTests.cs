using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.HandySync;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class HandySyncAdjustmentTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [TestMethod]
    public async Task DifferentViewsSuppressOnlyTheirOwnAdjustedValues()
    {
        using var fixture = new Fixture();
        using var first = fixture.Controller.AttachView(new View());
        using var second = fixture.Controller.AttachView(new View());
        first.SetAdjusting(HandySyncSlider.Offset, true);
        second.SetAdjusting(HandySyncSlider.Stroke, true);
        await fixture.Poll();
        Assert.AreEqual(-1000, fixture.Controller.State.Current.OffsetMilliseconds);
        Assert.AreEqual(0, fixture.Controller.State.Current.StrokeMinimumPercent);
        first.SetAdjusting(HandySyncSlider.Offset, false);
        await fixture.Poll();
        Assert.AreEqual(250, fixture.Controller.State.Current.OffsetMilliseconds);
        Assert.AreEqual(0, fixture.Controller.State.Current.StrokeMinimumPercent);
        second.SetAdjusting(HandySyncSlider.Stroke, false);
        await fixture.Poll();
        Assert.AreEqual(20, fixture.Controller.State.Current.StrokeMinimumPercent);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EndingOneViewDoesNotEndAnotherViewsAdjustmentOfTheSameValue(bool stroke)
    {
        using var fixture = new Fixture();
        using var first = fixture.Controller.AttachView(new View());
        using var second = fixture.Controller.AttachView(new View());
        var slider = stroke ? HandySyncSlider.Stroke : HandySyncSlider.Offset;
        first.SetAdjusting(slider, true);
        second.SetAdjusting(slider, true);
        first.SetAdjusting(slider, false);
        await fixture.Poll();
        Assert.AreEqual(stroke ? 0 : -1000, stroke ? fixture.Controller.State.Current.StrokeMinimumPercent : fixture.Controller.State.Current.OffsetMilliseconds);
        second.SetAdjusting(slider, false);
        await fixture.Poll();
        Assert.AreEqual(stroke ? 20 : 250, stroke ? fixture.Controller.State.Current.StrokeMinimumPercent : fixture.Controller.State.Current.OffsetMilliseconds);
    }

    [DataTestMethod]
    [DataRow("hide")]
    [DataRow("unregister")]
    [DataRow("dispose")]
    public async Task CleanupClearsBothInputsAndOldRegistrationsCannotRearmThem(string cleanup)
    {
        using var fixture = new Fixture();
        var view = new View();
        using var registration = fixture.Controller.AttachView(view);
        Assert.AreSame(registration, fixture.Controller.AttachView(view), "Duplicate attachment must not create another input owner.");
        registration.SetAdjusting(HandySyncSlider.Offset, true);
        registration.SetAdjusting(HandySyncSlider.Stroke, true);
        if (cleanup == "hide") registration.SetVisible(false);
        else if (cleanup == "unregister") fixture.Controller.DetachView(view);
        else registration.Dispose();

        registration.SetAdjusting(HandySyncSlider.Offset, true);
        registration.SetAdjusting(HandySyncSlider.Stroke, true);
        registration.SetVisible(true);
        await fixture.Poll();
        Assert.AreEqual(250, fixture.Controller.State.Current.OffsetMilliseconds);
        Assert.AreEqual(20, fixture.Controller.State.Current.StrokeMinimumPercent);
        if (cleanup == "hide") return;

        using var replacement = fixture.Controller.AttachView(view);
        replacement.SetAdjusting(HandySyncSlider.Offset, true);
        registration.SetAdjusting(HandySyncSlider.Offset, false);
        registration.Dispose();
        fixture.RemoteOffset = 400;
        await fixture.Poll();
        Assert.AreEqual(250, fixture.Controller.State.Current.OffsetMilliseconds, "A stale registration cannot clear the replacement's input.");
        replacement.SetAdjusting(HandySyncSlider.Offset, false);
        await fixture.Poll();
        Assert.AreEqual(400, fixture.Controller.State.Current.OffsetMilliseconds);
    }

    [TestMethod]
    public async Task PollUsesAdjustmentNotificationsThatArriveWhileTheReadIsPending()
    {
        using var fixture = new Fixture();
        using var registration = fixture.Controller.AttachView(new View());
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.BeforeOffsetResponse = async () => { started.TrySetResult(); await release.Task; };
        var poll = fixture.Poll();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        registration.SetAdjusting(HandySyncSlider.Offset, true);
        release.SetResult();
        await poll.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(-1000, fixture.Controller.State.Current.OffsetMilliseconds);
        registration.SetAdjusting(HandySyncSlider.Offset, false);
        await fixture.Poll();
        Assert.AreEqual(250, fixture.Controller.State.Current.OffsetMilliseconds);
    }

    [TestMethod]
    public void InputNotificationsAfterSessionDisposalAreIgnored()
    {
        using var fixture = new Fixture();
        var registration = fixture.Controller.AttachView(new View());
        registration.SetAdjusting(HandySyncSlider.Offset, true);
        fixture.Controller.Dispose();
        var revision = fixture.Controller.State.Current.Revision;
        registration.SetVisible(true);
        registration.SetAdjusting(HandySyncSlider.Stroke, true);
        registration.Dispose();
        Assert.AreEqual(revision, fixture.Controller.State.Current.Revision);
    }

    [STATestMethod]
    public void SliderNotifiesBeginBeforeValueAndDoesNotDuplicateEndOrNotifyForRendering()
    {
        using var slider = new DeviceSliderControl { Size = new Size(220, 40) };
        _ = slider.Handle;
        var events = new List<string>();
        slider.AdjustmentChanged += (_, e) => events.Add(e.IsAdjusting ? "begin" : "end");
        slider.ValuesChanged += (_, _) => events.Add("value");
        Mouse(slider, "OnMouseDown", 100);
        Mouse(slider, "OnMouseUp", 100);
        slider.Capture = false;
        slider.SetValues(50, 0);
        CollectionAssert.AreEqual(new[] { "begin", "value", "end" }, events);
    }

    [STATestMethod]
    [DataRow("hide")]
    [DataRow("disable")]
    [DataRow("destroy-handle")]
    [DataRow("dispose")]
    public void SliderLifecycleEndsAnAdjustmentExactlyOnce(string cleanup)
    {
        using var slider = new DeviceSliderControl { Size = new Size(220, 40) };
        _ = slider.Handle;
        var transitions = new List<bool>();
        slider.AdjustmentChanged += (_, e) => transitions.Add(e.IsAdjusting);
        Mouse(slider, "OnMouseDown", 0);
        Assert.IsTrue(slider.IsBeingAdjusted);
        if (cleanup == "hide") slider.Hide();
        else if (cleanup == "disable") slider.Enabled = false;
        else if (cleanup == "destroy-handle") typeof(Control).GetMethod("DestroyHandle", PrivateInstance)!.Invoke(slider, null);
        else slider.Dispose();
        Assert.IsFalse(slider.IsBeingAdjusted);
        CollectionAssert.AreEqual(new[] { true, false }, transitions);
    }

    [STATestMethod]
    [DataRow(false, false, "release")]
    [DataRow(true, false, "release")]
    [DataRow(false, false, "capture-loss")]
    [DataRow(true, false, "capture-loss")]
    [DataRow(false, false, "hide")]
    [DataRow(true, false, "hide")]
    [DataRow(false, false, "mode-switch")]
    [DataRow(true, false, "mode-switch")]
    [DataRow(false, true, "capture-loss")]
    [DataRow(true, true, "capture-loss")]
    [DataRow(false, true, "hide")]
    [DataRow(true, true, "hide")]
    public void FormBindingsSuppressStationaryDragsAndRecoverAfterCleanup(bool minimal, bool stroke, string cleanup)
    {
        using var fixture = new Fixture(createController: false);
        using var form = new ScriptSyncPilot.HandySync.MainForm(new AppSettings { DeviceOffsetMs = -1000 },
            _ => throw new AssertFailedException("No connection workflow expected."), _ => { });
        form.Show();
        if (minimal) form.EnterMinimalMode();
        Application.DoEvents();
        var controller = form.SessionController;
        controller.ReplaceHandyClient(fixture.Client);
        controller.DeviceControlsSupported = true;
        controller.AcceptOffset(-1000);
        controller.AcceptStroke(0, 100);
        Control surface = minimal ? form.MinimalView! : form;
        var slider = Descendants(surface).OfType<DeviceSliderControl>().Single(control => control.IsRange == stroke);
        Mouse(slider, "OnMouseDown", stroke ? 0 : -1000);
        Assert.IsTrue(slider.IsBeingAdjusted);
        controller.PollDeviceValuesAsync(fixture.Host).GetAwaiter().GetResult();
        Assert.AreEqual(stroke ? 0 : -1000, stroke ? controller.State.Current.StrokeMinimumPercent : controller.State.Current.OffsetMilliseconds);
        Assert.AreEqual(0, stroke ? controller.StrokeEditVersion : controller.OffsetEditVersion, "The stationary drag must not depend on a value-change event.");

        if (cleanup == "release") Mouse(slider, "OnMouseUp", stroke ? 0 : -1000);
        else if (cleanup == "capture-loss") slider.Capture = false;
        else if (cleanup == "hide") surface.Hide();
        else if (minimal) form.ExitMinimalMode();
        else form.EnterMinimalMode();

        Assert.IsFalse(slider.IsBeingAdjusted);
        controller.PollDeviceValuesAsync(fixture.Host).GetAwaiter().GetResult();
        Assert.AreEqual(stroke ? 20 : 250, stroke ? controller.State.Current.StrokeMinimumPercent : controller.State.Current.OffsetMilliseconds);
        if (cleanup == "hide")
        {
            Mouse(slider, "OnMouseDown", stroke ? 0 : -1000);
            Assert.IsFalse(slider.IsBeingAdjusted, "A queued input for a hidden control must not restart a drag.");
            surface.Show();
            fixture.RemoteOffset = 400;
            controller.PollDeviceValuesAsync(fixture.Host).GetAwaiter().GetResult();
            Assert.AreEqual(400, controller.State.Current.OffsetMilliseconds, "Showing a view must not restore its old drag.");
        }
        Assert.IsTrue(fixture.Methods.All(method => method == HttpMethod.Get));
    }

    private static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(Descendants(child)));
    private static void Mouse(DeviceSliderControl slider, string method, int value)
    {
        var point = (PointF)typeof(DeviceSliderControl).GetMethod("ValueToPoint", PrivateInstance)!.Invoke(slider, [value])!;
        typeof(DeviceSliderControl).GetMethod(method, PrivateInstance)!.Invoke(slider,
            [new MouseEventArgs(MouseButtons.Left, 1, (int)point.X, (int)point.Y, 0)]);
    }

    private sealed class Fixture : IDisposable
    {
        public Host Host { get; } = new();
        private readonly HandySyncSessionController? _controller;
        public HandySyncSessionController Controller => _controller ?? throw new InvalidOperationException("The form owns this fixture's session.");
        public HandyApiClient Client { get; }
        public int RemoteOffset { get; set; } = 250;
        public Func<Task>? BeforeOffsetResponse { get; set; }
        public List<HttpMethod> Methods { get; } = [];
        public Fixture(bool createController = true)
        {
            Client = new HandyApiClient("synthetic-key", new Handler(async request =>
            {
                Methods.Add(request.Method);
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/api/hstp/offset" && BeforeOffsetResponse is { } before) await before();
                var body = path switch
                {
                    "/api/hstp/offset" => JsonSerializer.Serialize(new { result = new { offset = RemoteOffset } }),
                    "/api/slider/stroke" => "{\"result\":{\"min\":0.2,\"max\":0.8,\"min_absolute\":20,\"max_absolute\":90}}",
                    "/api/slider/state" => "{\"result\":{\"motor_temp\":30}}",
                    _ => throw new AssertFailedException("Unexpected fake device operation.")
                };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
            }), new Uri("https://example.invalid/api/"));
            if (!createController) return;
            _controller = new HandySyncSessionController(Host, new HandySyncSessionState(), () => Task.FromResult(false), () => Task.CompletedTask);
            Controller.ReplaceHandyClient(Client);
            Controller.DeviceControlsSupported = true;
            Controller.AcceptOffset(-1000, HandySyncValueHealth.Applied);
            Controller.AcceptStroke(0, 100, HandySyncValueHealth.Applied);
        }
        public Task Poll() => Controller.PollDeviceValuesAsync(Host);
        public void Dispose() { _controller?.Dispose(); Client.Dispose(); }
    }
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
    private sealed class View : IHandySyncSessionView
    {
        public void OnSessionStateChanged(HandySyncSessionViewState state) { }
        public void OnSessionLogMessage(string message) { }
    }
    private sealed class Host : IHandySyncSessionHost, IHandyDevicePollHost
    {
        public AppSettings Settings { get; } = new();
        public Funscript? Script => null;
        public bool IsClosing => false;
        public CancellationToken LifetimeCancellation => CancellationToken.None;
        public void Post(Action callback) => throw new AssertFailedException("No form dispatch expected.");
        public void Log(string message) { }
        public void ReportPollFailure(string endpoint, Exception error, int failureCount) => Assert.Fail(error.Message);
    }
}
