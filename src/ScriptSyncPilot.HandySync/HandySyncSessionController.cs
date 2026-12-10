using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.HandySync;

/// <summary>
/// Shared command boundary for the normal and minimal views. The current
/// MainForm supplies the existing lifecycle implementations; the controller
/// owns the public session surface so a second view never reaches into form
/// controls or creates a competing session.
/// </summary>
internal sealed class HandySyncSessionController : IDisposable
{
    public readonly System.Windows.Forms.Timer SyncTimer = new() { Interval = 3000 };
    public readonly System.Windows.Forms.Timer DevicePollTimer = new() { Interval = 5000 };
    public readonly SemaphoreSlim DeviceCommandGate = new(1, 1);
    public readonly SemaphoreSlim SessionTransitionGate = new(1, 1);
    public readonly CancellationTokenSource LifetimeCts = new();
    public CancellationTokenSource? OffsetWriteCts;
    public CancellationTokenSource? StrokeWriteCts;
    public bool DeviceControlsSupported;
    public bool HasDeviceSlider = true;
    public bool DevicePollBusy;
    public int DevicePollTick;
    public int OffsetEditVersion;
    public int StrokeEditVersion;
    public int OffsetInitialReadEditVersion;
    public int StrokeInitialReadEditVersion;
    public bool OffsetInitialReadFailed;
    public bool StrokeInitialReadFailed;
    public bool OffsetWriteFailed;
    public bool StrokeWriteFailed;
    public readonly Dictionary<string, int> PollFailureCounts = new();
    public bool OffsetWriteInFlight;
    public bool StrokeWriteInFlight;
    public int? LastDeviceOffset;
    public HandyApiClient.SliderStroke? LastDeviceStroke;
    public double? StrokeMinAbsolute;
    public double? StrokeMaxAbsolute;
    public double? TemperatureHighTrigger;
    public double? TemperatureHysteresis;
    public DeviceTemperatureBand TemperatureBand = DeviceTemperatureBand.Normal;
    public long ClockOffsetMs;

    private readonly Func<Task> _attachMpv;
    private readonly Func<Task> _detachMpv;
    private readonly Func<Task<bool>> _connectHandy;
    private readonly Func<Task> _disconnectHandy;
    private readonly Func<bool, Task> _setVideoPaused;
    private readonly Action<int> _setOffset;
    private readonly Action<int, int> _setStrokeRange;
    private readonly List<IHandySyncSessionView> _views = [];

    public HandySyncSessionController(
        IHandySyncSessionHost host,
        HandySyncSessionState state,
        Func<Task> attachMpv,
        Func<Task> detachMpv,
        Func<Task<bool>> connectHandy,
        Func<Task> disconnectHandy,
        Func<bool, Task> setVideoPaused,
        Action<int> setOffset,
        Action<int, int> setStrokeRange)
    {
        Host = host ?? throw new ArgumentNullException(nameof(host));
        State = state ?? throw new ArgumentNullException(nameof(state));
        _attachMpv = attachMpv ?? throw new ArgumentNullException(nameof(attachMpv));
        _detachMpv = detachMpv ?? throw new ArgumentNullException(nameof(detachMpv));
        _connectHandy = connectHandy ?? throw new ArgumentNullException(nameof(connectHandy));
        _disconnectHandy = disconnectHandy ?? throw new ArgumentNullException(nameof(disconnectHandy));
        _setVideoPaused = setVideoPaused ?? throw new ArgumentNullException(nameof(setVideoPaused));
        _setOffset = setOffset ?? throw new ArgumentNullException(nameof(setOffset));
        _setStrokeRange = setStrokeRange ?? throw new ArgumentNullException(nameof(setStrokeRange));
        State.Changed += OnStateChanged;
    }

    public HandySyncSessionState State { get; }
    public IHandySyncSessionHost Host { get; }

    public void AttachView(IHandySyncSessionView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (_views.Contains(view)) return;
        _views.Add(view);
        view.OnSessionStateChanged(State.Current);
    }

    public void DetachView(IHandySyncSessionView view) => _views.Remove(view);

    public void PublishLog(string message)
    {
        foreach (var view in _views.ToArray()) view.OnSessionLogMessage(message);
    }

    private void OnStateChanged(HandySyncSessionViewState state)
    {
        foreach (var view in _views.ToArray()) view.OnSessionStateChanged(state);
    }
    public HandyApiClient? Handy { get; set; }
    public MpvSession? Mpv { get; set; }
    public bool IsClosing { get; set; }
    public bool AllowClose { get; set; }
    public bool HandyDisconnecting { get; set; }

    public Task AttachMpvAsync() => _attachMpv();
    public Task DetachMpvAsync() => _detachMpv();
    public Task<bool> ConnectHandyAsync() => _connectHandy();
    public Task DisconnectHandyAsync() => _disconnectHandy();
    public Task SetVideoPausedAsync(bool paused) => _setVideoPaused(paused);
    public void SetOffset(int milliseconds) => _setOffset(milliseconds);
    public void SetStrokeRange(int minimumPercent, int maximumPercent) => _setStrokeRange(minimumPercent, maximumPercent);

    public void ScheduleOffsetWrite(int offset)
    {
        var client = Handy;
        if (client is null || !DeviceControlsSupported || HandyDisconnecting) return;
        OffsetWriteCts?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(LifetimeCts.Token);
        OffsetWriteCts = cancellation;
        _ = WriteOffsetAfterDebounceAsync(client, offset, cancellation);
    }

    private async Task WriteOffsetAfterDebounceAsync(HandyApiClient client, int offset, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            await Task.Delay(200, token);
            await DeviceCommandGate.WaitAsync(token);
            try
            {
                if (token.IsCancellationRequested || !DeviceControlsSupported || HandyDisconnecting
                    || !ReferenceEquals(Handy, client) || !ReferenceEquals(OffsetWriteCts, cancellation)) return;
                OffsetWriteInFlight = true;
                await client.SetOffsetAsync(offset, token);
                if (token.IsCancellationRequested || !ReferenceEquals(OffsetWriteCts, cancellation)) return;
                OffsetWriteFailed = false;
                OffsetInitialReadFailed = false;
                LastDeviceOffset = offset;
                Host.SetOffsetState("applied");
                Host.Log($"Device offset applied: {offset} ms.");
            }
            finally { OffsetWriteInFlight = false; DeviceCommandGate.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or ObjectDisposedException)
        {
            if (!token.IsCancellationRequested && ReferenceEquals(OffsetWriteCts, cancellation))
            {
                OffsetWriteFailed = true;
                Host.SetOffsetState("not confirmed");
                Host.Log($"Device offset write failed: {ex.Message}");
            }
        }
        finally
        {
            if (ReferenceEquals(OffsetWriteCts, cancellation)) OffsetWriteCts = null;
            cancellation.Dispose();
        }
    }

    public void ScheduleStrokeWrite(int minimum, int maximum)
    {
        var client = Handy;
        if (client is null || !DeviceControlsSupported || !HasDeviceSlider || HandyDisconnecting) return;
        StrokeWriteCts?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(LifetimeCts.Token);
        StrokeWriteCts = cancellation;
        _ = WriteStrokeAfterDebounceAsync(client, minimum, maximum, cancellation);
    }

    public async Task PollDeviceValuesAsync(Func<Task> poll)
    {
        ArgumentNullException.ThrowIfNull(poll);
        if (DevicePollBusy || Handy is null || !DeviceControlsSupported || HandyDisconnecting || IsClosing)
            return;
        DevicePollBusy = true;
        if (!await DeviceCommandGate.WaitAsync(0))
        {
            DevicePollBusy = false;
            return;
        }

        try { await poll(); }
        finally
        {
            DeviceCommandGate.Release();
            DevicePollBusy = false;
        }
    }

    private async Task WriteStrokeAfterDebounceAsync(HandyApiClient client, int minimum, int maximum, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            await Task.Delay(200, token);
            await DeviceCommandGate.WaitAsync(token);
            try
            {
                if (token.IsCancellationRequested || !DeviceControlsSupported || !HasDeviceSlider || HandyDisconnecting
                    || !ReferenceEquals(Handy, client) || !ReferenceEquals(StrokeWriteCts, cancellation)) return;
                StrokeWriteInFlight = true;
                var accepted = await client.SetStrokeAsync(DeviceControlLogic.ToRelativeStroke(minimum), DeviceControlLogic.ToRelativeStroke(maximum), token);
                if (token.IsCancellationRequested || !ReferenceEquals(StrokeWriteCts, cancellation)) return;
                StrokeWriteFailed = false;
                StrokeInitialReadFailed = false;
                LastDeviceStroke = accepted;
                StrokeMinAbsolute = accepted.MinAbsolute;
                StrokeMaxAbsolute = accepted.MaxAbsolute;
                Host.ApplyAcceptedStrokeRange(accepted);
                Host.SetStrokeState("applied");
                Host.Log($"Device stroke applied: {accepted.Min:P0}-{accepted.Max:P0} ({accepted.MinAbsolute:F1}-{accepted.MaxAbsolute:F1} mm).");
            }
            finally { StrokeWriteInFlight = false; DeviceCommandGate.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HandyApiException or HttpRequestException or IOException or ObjectDisposedException)
        {
            if (!token.IsCancellationRequested && ReferenceEquals(StrokeWriteCts, cancellation))
            {
                StrokeWriteFailed = true;
                Host.SetStrokeState("not confirmed");
                Host.Log($"Device stroke write failed: {ex.Message}");
            }
        }
        finally
        {
            if (ReferenceEquals(StrokeWriteCts, cancellation)) StrokeWriteCts = null;
            cancellation.Dispose();
        }
    }

    public void Dispose()
    {
        State.Changed -= OnStateChanged;
        _views.Clear();
        SyncTimer.Dispose();
        DevicePollTimer.Dispose();
        LifetimeCts.Cancel();
        LifetimeCts.Dispose();
        DeviceCommandGate.Dispose();
        SessionTransitionGate.Dispose();
        Handy?.Dispose();
        Mpv?.Dispose();
    }
}
