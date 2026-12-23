using ScriptSyncPilot.Common;
using System.Collections.ObjectModel;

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
    private long _revision;
    private long _documentRevision;
    private long _playbackGeneration;
    private Guid _documentIdentity = Guid.NewGuid();
    private EditorSessionState? _publishedState;
    private EditorDocumentState? _publishedDocument;
    private Funscript? _publishedDocumentSource;
    private string? _publishedDocumentPath;

    internal event Action<EditorSessionState>? StateChanged;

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

    internal EditorSessionState State => _publishedState ?? PublishState(documentChanged: true);

    internal EditorSessionState PublishState(bool documentChanged = false, int? selectedActionIndex = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (documentChanged)
        {
            _documentRevision++;
            _documentIdentity = Guid.NewGuid();
        }

        if (documentChanged || _publishedDocument is null || !ReferenceEquals(_publishedDocumentSource, Document)
            || !string.Equals(_publishedDocumentPath, DocumentPath, StringComparison.Ordinal))
        {
            if (!documentChanged) _documentRevision++;
            _documentIdentity = Guid.NewGuid();
            _publishedDocumentSource = Document;
            _publishedDocumentPath = DocumentPath;
            _publishedDocument = new EditorDocumentState(_documentIdentity, _documentRevision, DocumentPath,
                Array.AsReadOnly(Document.Actions.ToArray()));
        }
        var document = _publishedDocument;
        var selectionHistory = new EditorSelectionHistoryState(
            selectedActionIndex, History.CanUndo, History.CanRedo, History.IsDirty);
        var playback = Playback is { } mpv
            ? new EditorPlaybackState(_playbackGeneration, true, mpv.IsPaused, mpv.PositionSeconds,
                mpv.DurationSeconds, mpv.FrameRate, mpv.Speed)
            : new EditorPlaybackState(_playbackGeneration, false, true, 0, 0, null, null);
        var commands = new EditorCommandAvailabilityState(
            CanSave: DocumentPath is not null || Document.Actions.Count > 0,
            CanUndo: History.CanUndo,
            CanRedo: History.CanRedo,
            CanTransport: Playback is not null,
            CanSeek: Playback is not null,
            CanChangeSpeed: Playback is not null);

        _publishedState = new EditorSessionState(++_revision, document, selectionHistory, playback, commands);
        StateChanged?.Invoke(_publishedState);
        return _publishedState;
    }

    internal MpvSession CreatePlayback()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _playbackGeneration++;
        return _createPlayback();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Playback?.Dispose();
        Playback = null;
        StateChanged = null;
    }
}

internal sealed record EditorSessionState(
    long Revision,
    EditorDocumentState Document,
    EditorSelectionHistoryState SelectionHistory,
    EditorPlaybackState Playback,
    EditorCommandAvailabilityState Commands);

internal sealed record EditorDocumentState(
    Guid Identity,
    long Revision,
    string? Path,
    ReadOnlyCollection<FunscriptAction> Actions);

internal sealed record EditorSelectionHistoryState(
    int? SelectedActionIndex,
    bool CanUndo,
    bool CanRedo,
    bool IsDirty);

internal sealed record EditorPlaybackState(
    long Generation,
    bool IsConnected,
    bool IsPaused,
    double PositionSeconds,
    double DurationSeconds,
    double? FrameRate,
    double? Speed);

internal sealed record EditorCommandAvailabilityState(
    bool CanSave,
    bool CanUndo,
    bool CanRedo,
    bool CanTransport,
    bool CanSeek,
    bool CanChangeSpeed);
