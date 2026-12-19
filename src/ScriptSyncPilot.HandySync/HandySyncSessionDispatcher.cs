namespace ScriptSyncPilot.HandySync;

internal interface IHandySyncSessionDispatcher : IDisposable
{
    T Invoke<T>(Func<T> commit);
    void Invoke(Action commit);
    void Notify(Action notification);
    void Post(Action callback);
}

/// <summary>
/// Serializes short synchronous state commits. Notifications run in commit order on the
/// application context, outside the committing operation. Transport work never waits for delivery.
/// </summary>
internal sealed class HandySyncSessionDispatcher : IHandySyncSessionDispatcher
{
    private readonly object _gate = new();
    private readonly Queue<Action> _notifications = new();
    private readonly SynchronizationContext? _context;
    private readonly int _deliveryThreadId;
    private readonly bool _ownsContext;
    private int _commitDepth;
    private bool _scheduled;
    private bool _draining;
    private bool _deliveryStopped;
    private int _disposed;

    public HandySyncSessionDispatcher(SynchronizationContext? context = null, int? deliveryThreadId = null, bool ownsContext = false)
    {
        _context = context;
        _deliveryThreadId = deliveryThreadId ?? Environment.CurrentManagedThreadId;
        _ownsContext = ownsContext;
    }

    public static HandySyncSessionDispatcher ForApplicationThread() => SynchronizationContext.Current is WindowsFormsSynchronizationContext context
        ? new(context)
        : new(new WindowsFormsSynchronizationContext(), ownsContext: true);

    public T Invoke<T>(Func<T> commit)
    {
        try
        {
            lock (_gate)
            {
                _commitDepth++;
                try { return commit(); }
                finally { _commitDepth--; }
            }
        }
        finally { ScheduleNotifications(); }
    }

    public void Invoke(Action commit) => Invoke(() => { commit(); return true; });

    public void Notify(Action notification)
    {
        lock (_gate)
        {
            if (_deliveryStopped) return;
            _notifications.Enqueue(notification);
        }
        ScheduleNotifications();
    }

    // Unlike notification delivery, Post always yields, including on the application thread.
    public void Post(Action callback) => PostToContext(() => Invoke(() =>
    {
        if (!_deliveryStopped) callback();
    }));

    private void ScheduleNotifications()
    {
        lock (_gate)
        {
            if (_deliveryStopped || _commitDepth != 0 || _scheduled || _draining || _notifications.Count == 0) return;
            _scheduled = true;
        }
        if (_context is null || Environment.CurrentManagedThreadId == _deliveryThreadId) DrainNotifications();
        else PostToContext(DrainNotifications);
    }

    private void DrainNotifications()
    {
        lock (_gate)
        {
            _scheduled = false;
            if (_deliveryStopped || _draining) return;
            _draining = true;
        }
        try
        {
            while (true)
            {
                Action notification;
                lock (_gate)
                {
                    if (_deliveryStopped || !_notifications.TryDequeue(out notification!)) return;
                }
                notification();
            }
        }
        finally
        {
            lock (_gate) _draining = false;
            ScheduleNotifications();
        }
    }

    private void PostToContext(Action callback)
    {
        lock (_gate) { if (_deliveryStopped) return; }
        if (_context is null) ThreadPool.QueueUserWorkItem(_ => callback());
        else
        {
            try { _context.Post(_ => callback(), null); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.InvalidAsynchronousStateException)
            {
                // The message loop/context has ended. State commits and deferred cleanup remain usable.
                StopDelivery();
            }
        }
    }

    private void StopDelivery()
    {
        lock (_gate)
        {
            _deliveryStopped = true;
            _notifications.Clear();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        StopDelivery();
        if (_ownsContext && _context is IDisposable context) context.Dispose();
    }
}
