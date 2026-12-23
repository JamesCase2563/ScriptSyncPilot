using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.FunscriptEditor;

/// <summary>Creates and owns the single editor session for an application lifetime.</summary>
internal sealed class EditorApplication : IDisposable
{
    private readonly Func<Funscript> _createDocument;
    private readonly Func<ActionHistory> _createHistory;
    private readonly Func<MpvSession> _createPlayback;
    private EditorSession? _session;
    private bool _disposed;

    public EditorApplication(
        Func<Funscript>? createDocument = null,
        Func<ActionHistory>? createHistory = null,
        Func<MpvSession>? createPlayback = null)
    {
        _createDocument = createDocument ?? (() => new Funscript());
        _createHistory = createHistory ?? (() => new ActionHistory());
        _createPlayback = createPlayback ?? (() => new MpvSession());
    }

    public EditorSession CreateSession()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_session is not null)
            throw new InvalidOperationException("The editor application already has a session.");

        _session = new EditorSession(_createDocument(), _createHistory(), _createPlayback);
        return _session;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session?.Dispose();
    }
}

/// <summary>Owns the editor's one document, history and optional playback connection.</summary>
internal sealed class EditorSession : IDisposable
{
    private readonly Func<MpvSession> _createPlayback;
    private bool _disposed;

    internal EditorSession(Funscript document, ActionHistory history, Func<MpvSession> createPlayback)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        History = history ?? throw new ArgumentNullException(nameof(history));
        _createPlayback = createPlayback ?? throw new ArgumentNullException(nameof(createPlayback));
    }

    internal Funscript Document { get; set; }
    internal string? DocumentPath { get; set; }
    internal ActionHistory History { get; }
    internal MpvSession? Playback { get; set; }

    internal MpvSession CreatePlayback()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _createPlayback();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Playback?.Dispose();
        Playback = null;
    }
}
