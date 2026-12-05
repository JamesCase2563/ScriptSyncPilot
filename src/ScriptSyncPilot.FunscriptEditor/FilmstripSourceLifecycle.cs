namespace ScriptSyncPilot.FunscriptEditor;

internal sealed class FilmstripSourceLifecycle
{
    private readonly object _gate = new();
    private FilmstripSourceIdentity? _activeSource;

    public bool Activate(FilmstripSourceIdentity source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            if (_activeSource == source) return false;
            _activeSource = source;
            return true;
        }
    }

    public void Reset(FilmstripSourceIdentity? source = null)
    {
        lock (_gate) _activeSource = source;
    }

    public bool IsCurrent(FilmstripSourceIdentity source)
    {
        lock (_gate) return _activeSource is not null && _activeSource == source;
    }
}
