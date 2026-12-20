namespace ScriptSyncPilot.HandySync;

/// <summary>Translates view-local drag/visibility events into registration-scoped session inputs.</summary>
internal sealed class HandySyncSliderInputs : IDisposable
{
    private readonly Control _owner;
    private readonly DeviceSliderControl _offset;
    private readonly DeviceSliderControl _stroke;
    private readonly IHandySyncViewRegistration _registration;
    private bool _disposed;

    public HandySyncSliderInputs(Control owner, DeviceSliderControl offset, DeviceSliderControl stroke,
        IHandySyncViewRegistration registration)
    {
        _owner = owner;
        _offset = offset;
        _stroke = stroke;
        _registration = registration;
        _offset.AdjustmentChanged += OnOffsetAdjustment;
        _stroke.AdjustmentChanged += OnStrokeAdjustment;
        _owner.VisibleChanged += OnVisibilityChanged;
        _owner.Disposed += OnOwnerDisposed;
        OnVisibilityChanged(owner, EventArgs.Empty);
    }

    private void OnOffsetAdjustment(object? sender, DeviceSliderControl.AdjustmentChangedEventArgs e) =>
        _registration.SetAdjusting(HandySyncSlider.Offset, e.IsAdjusting);
    private void OnStrokeAdjustment(object? sender, DeviceSliderControl.AdjustmentChangedEventArgs e) =>
        _registration.SetAdjusting(HandySyncSlider.Stroke, e.IsAdjusting);
    private void OnVisibilityChanged(object? sender, EventArgs e)
    {
        if (!_owner.Visible) CancelAdjustments();
        _registration.SetVisible(_owner.Visible);
    }
    private void CancelAdjustments()
    {
        _offset.CancelAdjustment();
        _stroke.CancelAdjustment();
    }
    private void OnOwnerDisposed(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelAdjustments();
        _registration.Dispose();
        _offset.AdjustmentChanged -= OnOffsetAdjustment;
        _stroke.AdjustmentChanged -= OnStrokeAdjustment;
        _owner.VisibleChanged -= OnVisibilityChanged;
        _owner.Disposed -= OnOwnerDisposed;
    }
}
