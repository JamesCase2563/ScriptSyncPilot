namespace ScriptSyncPilot.FunscriptEditor;

internal sealed class FilmstripSourceLifecycle
{
    private readonly object _gate = new();
    private FilmstripSourceIdentity? _activeSource;
    private long? _activeRangeGeneration;

    public bool Activate(FilmstripSourceIdentity source) => Activate(source, 0);

    public bool Activate(FilmstripSourceIdentity source, long rangeGeneration)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            var sourceChanged = _activeSource != source;
            _activeSource = source;
            _activeRangeGeneration = rangeGeneration;
            return sourceChanged;
        }
    }

    public void Reset(FilmstripSourceIdentity? source = null)
    {
        lock (_gate)
        {
            _activeSource = source;
            _activeRangeGeneration = null;
        }
    }

    public bool IsCurrent(FilmstripSourceIdentity source)
    {
        lock (_gate) return _activeSource is not null && _activeSource == source;
    }

    public bool IsCurrent(FilmstripSourceIdentity source, long rangeGeneration)
    {
        lock (_gate)
        {
            return _activeSource is not null
                && _activeSource == source
                && _activeRangeGeneration == rangeGeneration;
        }
    }
}
