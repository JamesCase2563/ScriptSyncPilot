namespace ScriptSyncPilot.HandySync;

/// <summary>Composes one application session and owns dependencies it creates.</summary>
internal sealed class HandySyncApplication : IDisposable
{
    private readonly object _gate = new();
    private readonly Func<string, HandyApiClient> _createHandyClient;
    private readonly HandySyncSettingsPersistence _persistence;
    private readonly TimeSpan? _disconnectDrainTimeout;
    private IHandySyncSessionDispatcher? _dispatcher;
    private readonly Func<IHandySyncSessionDispatcher> _dispatcherFactory;
    private readonly bool _ownsDispatcher;
    private HandySyncSessionController? _session;
    private bool _disposed;

    public AppSettings Settings { get; }
    public string StartupScriptPath { get; }
    public string? SettingsLoadError { get; }
    public string? StartupNotice { get; }
    public string StartupStatus { get; }
    public Action<string>? ReportSettingsError { get; }
    public Task DisposalCompleted
    {
        get { lock (_gate) return _session?.DisposalCompleted ?? Task.CompletedTask; }
    }

    public HandySyncApplication(AppSettings settings, Func<string, HandyApiClient> createHandyClient,
        Action<AppSettings>? saveSettings = null, Action<string>? reportSettingsError = null,
        TimeSpan? disconnectDrainTimeout = null, string? settingsLoadError = null,
        IHandySyncSessionDispatcher? dispatcher = null,
        Func<IHandySyncSessionDispatcher>? dispatcherFactory = null)
    {
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        StartupScriptPath = settings.LastScriptPath;
        _createHandyClient = createHandyClient ?? throw new ArgumentNullException(nameof(createHandyClient));
        if (dispatcher is not null && dispatcherFactory is not null)
            throw new ArgumentException("Supply an existing dispatcher or a dispatcher factory, not both.");
        SettingsLoadError = settingsLoadError;
        StartupNotice = settingsLoadError is not null
            ? $"Settings could not be loaded. Existing settings were not changed. {settingsLoadError}"
            : settings.RequiresKeyReentry
                ? "Please re-enter your Handy connection key. Legacy plaintext keys are no longer loaded; the key will be protected when settings are saved."
                : null;
        StartupStatus = settingsLoadError is not null
            ? "Settings not loaded; see log"
            : settings.RequiresKeyReentry ? "Connection key required" : "Idle";
        ReportSettingsError = reportSettingsError;
        _disconnectDrainTimeout = disconnectDrainTimeout;
        _persistence = new(settings, saveSettings ?? (value => value.Save()));
        _ownsDispatcher = dispatcher is null;
        _dispatcher = dispatcher;
        // Resolve on the application thread after the form has initialized WinForms,
        // rather than owning a context that later awaits may also start using.
        _dispatcherFactory = dispatcherFactory ?? HandySyncSessionDispatcher.ForApplicationThread;
    }

    public static HandySyncApplication Load(Func<AppSettings>? loadSettings = null,
        Func<string, HandyApiClient>? createHandyClient = null, Action<AppSettings>? saveSettings = null)
    {
        AppSettings settings;
        string? error = null;
        try { settings = (loadSettings ?? AppSettings.Load)(); }
        catch (SettingsException exception)
        {
            settings = new AppSettings();
            error = exception.Message;
        }
        return new(settings, createHandyClient ?? (key => new HandyApiClient(key)), saveSettings, settingsLoadError: error);
    }

    public HandySyncSessionController CreateSession(Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(log);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_session is not null) throw new InvalidOperationException("The application session has already been created.");
            _dispatcher ??= _dispatcherFactory()
                ?? throw new InvalidOperationException("The dispatcher factory did not create a dispatcher.");
            _session = new(Settings, log, new(), _createHandyClient, _dispatcher,
                disconnectDrainTimeout: _disconnectDrainTimeout, settingsPersistence: _persistence,
                settingsCanBeSaved: SettingsLoadError is null);
            _session.SetStatus(StartupStatus);
            _session.AcceptOffset(Settings.DeviceOffsetMs);
            _session.AcceptStroke(Settings.StrokeMinPercent, Settings.StrokeMaxPercent);
            _session.LoadSavedScriptIfPresent(StartupScriptPath);
            return _session;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _session?.Dispose(); }
            finally { if (_ownsDispatcher) _dispatcher?.Dispose(); }
        }
    }

}
