using ScriptSyncPilot.Common;
using System.Collections.ObjectModel;

namespace ScriptSyncPilot.FunscriptEditor;

/// <summary>Creates and owns the single editor session for an application lifetime.</summary>
internal sealed class EditorApplication : IDisposable
{
    private readonly Func<Funscript> _createDocument;
    private readonly Func<ActionHistory> _createHistory;
    private readonly Func<MpvSession> _createPlayback;
    private readonly IPlaybackProcessHost _playbackProcessHost;
    private readonly Func<SynchronizationContext> _createViewContext;
    private readonly Func<string, Funscript>? _loadDocument;
    private readonly Action<Funscript, string>? _saveDocument;
    private EditorSession? _session;
    private bool _disposed;

    public EditorApplication(
        Func<Funscript>? createDocument = null,
        Func<ActionHistory>? createHistory = null,
        Func<MpvSession>? createPlayback = null,
        Func<SynchronizationContext>? createViewContext = null,
        Func<string, Funscript>? loadDocument = null,
        Action<Funscript, string>? saveDocument = null,
        IPlaybackProcessHost? playbackProcessHost = null)
    {
        _createDocument = createDocument ?? (() => new Funscript());
        _createHistory = createHistory ?? (() => new ActionHistory());
        _createPlayback = createPlayback ?? (() => new MpvSession());
        _playbackProcessHost = playbackProcessHost ?? new SystemPlaybackProcessHost();
        _createViewContext = createViewContext ?? (() => SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext());
        _loadDocument = loadDocument;
        _saveDocument = saveDocument;
    }

    public EditorSession CreateSession()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_session is not null)
            throw new InvalidOperationException("The editor application already has a session.");

        _session = new EditorSession(_createDocument(), _createHistory(), _createPlayback, _createViewContext,
            _loadDocument, _saveDocument, _playbackProcessHost);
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
    private readonly Func<SynchronizationContext> _createViewContext;
    private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;
    private bool _disposed;
    private long _revision;
    private long _documentRevision;
    private long _playbackGeneration;
    private Guid _documentIdentity = Guid.NewGuid();
    private EditorSessionState? _publishedState;
    private EditorDocumentState? _publishedDocument;
    private Funscript? _publishedDocumentSource;
    private string? _publishedDocumentPath;
    private Funscript _document;
    private EditorEditingWorkflow _editing;
    private readonly EditorDocumentWorkflow _documents;
    private readonly EditorPlaybackWorkflow _playbackWorkflow;

    private readonly List<ViewRegistration> _views = [];
    internal event Action<EditorCommand>? CommandRequested;
    internal event Action<MpvSession>? PlaybackAttached;
    internal event Action<MpvSession>? PlaybackDisconnected;
    internal event Action<string>? PlaybackFailed;

    private sealed class ViewRegistration(EditorSession owner, IEditorSessionView view, SynchronizationContext context) : IEditorViewRegistration
    {
        public IEditorSessionView View { get; } = view;
        public SynchronizationContext Context { get; } = context;
        public bool Active { get; set; } = true;
        public bool Visible { get; set; } = true;
        public long LastDeliveredRevision { get; set; } = -1;
        public void Dispose() => owner.RemoveView(this);
        public void SetVisible(bool visible) => owner.SetViewVisible(this, visible);
    }

    internal IEditorViewRegistration RegisterView(IEditorSessionView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var context = _createViewContext() ?? SynchronizationContext.Current
            ?? throw new InvalidOperationException("The view context factory did not create a synchronization context.");
        var registration = new ViewRegistration(this, view, context);
        _views.Add(registration);
        QueueViewState(registration, State);
        return registration;
    }

    internal bool Dispatch(EditorCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (_disposed) return false;
        if (command is EditorDocumentCommand documentCommand && documentCommand.DocumentRevision != _documentRevision) return false;
        if (command is EditorPlaybackCommand playbackCommand
            && (playbackCommand.PlaybackGeneration != _playbackGeneration
                || (_playbackWorkflow.IsTransitioning && playbackCommand is (LaunchPlaybackCommand or AttachPlaybackCommand))
                || (Playback is null && playbackCommand is not LaunchPlaybackCommand and not AttachPlaybackCommand and not StopPlaybackCommand and not KeypadInputCommand))) return false;

        switch (command)
        {
            case EditorPlaybackCommand playback when playback is not KeypadInputCommand:
                _playbackWorkflow.Execute((EditorPlaybackCommand)command);
                return true;
            case SelectTimelineActionCommand select:
            {
                var changed = _editing.Select(select.Index);
                if (changed) PublishState();
                return changed;
            }
            case InsertTimelineActionCommand insert:
            {
                var changed = _editing.Insert(insert.At, insert.Position, insert.SelectResult);
                PublishState(documentChanged: changed);
                return changed;
            }
            case MoveTimelineActionCommand move:
            {
                var changed = _editing.Move(move.SourceAt, move.At, move.Position);
                PublishState(documentChanged: changed);
                return changed;
            }
            case DeleteTimelineActionCommand delete:
            {
                var changed = _editing.Delete(delete.Index);
                if (changed) PublishState(documentChanged: true);
                return changed;
            }
            case ReplaceTimelineActionsCommand replace:
            {
                var changed = _editing.Replace(replace.Actions);
                if (changed) PublishState(documentChanged: true);
                return changed;
            }
            case UndoTimelineCommand:
            {
                var changed = _editing.Undo();
                if (changed) PublishState(documentChanged: true);
                return changed;
            }
            case RedoTimelineCommand:
            {
                var changed = _editing.Redo();
                if (changed) PublishState(documentChanged: true);
                return changed;
            }
        }
        CommandRequested?.Invoke(command);
        return true;
    }

    internal EditorSession(Funscript document, ActionHistory history, Func<MpvSession> createPlayback,
        Func<SynchronizationContext> createViewContext, Func<string, Funscript>? loadDocument,
        Action<Funscript, string>? saveDocument, IPlaybackProcessHost? playbackProcessHost = null)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        History = history ?? throw new ArgumentNullException(nameof(history));
        ArgumentNullException.ThrowIfNull(createPlayback);
        _createPlayback = createPlayback;
        _createViewContext = createViewContext ?? throw new ArgumentNullException(nameof(createViewContext));
        _playbackWorkflow = new EditorPlaybackWorkflow(createPlayback, playbackProcessHost ?? new SystemPlaybackProcessHost());
        _playbackWorkflow.StateChanged += OnPlaybackWorkflowStateChanged;
        _playbackWorkflow.Attached += session => PostToOwnerThread(() => PlaybackAttached?.Invoke(session));
        _playbackWorkflow.Disconnected += session => PostToOwnerThread(() => PlaybackDisconnected?.Invoke(session));
        _playbackWorkflow.Failed += message => PostToOwnerThread(() => PlaybackFailed?.Invoke(message));
        _editing = new EditorEditingWorkflow(_document, History);
        _documents = CreateDocumentWorkflow(loadDocument, saveDocument);
    }

    internal Funscript Document
    {
        get => _document;
        private set
        {
            _document = value ?? throw new ArgumentNullException(nameof(value));
            _editing = new EditorEditingWorkflow(_document, History);
        }
    }
    internal string? DocumentPath { get; private set; }
    internal ActionHistory History { get; }
    internal MpvSession? Playback
    {
        get => _playbackWorkflow.Session;
        set => _playbackWorkflow.AdoptSessionForCompatibility(value);
    }
    internal EditorPlaybackWorkflow PlaybackWorkflow => _playbackWorkflow;
    internal bool IsCurrentPlayback(MpvSession session) => ReferenceEquals(_playbackWorkflow.Session, session);
    internal void ShutdownPlayback() => Dispatch(new StopPlaybackCommand(_playbackGeneration));
    internal int? SelectedActionIndex => _editing.SelectedActionIndex;
    internal long DocumentRevision => _documentRevision;
    internal bool IsDirty => History.IsDirty;
    internal bool CanUndo => History.CanUndo;
    internal bool CanRedo => History.CanRedo;

    private void OnPlaybackWorkflowStateChanged()
    {
        PostToOwnerThread(() => PublishState());
    }

    private void PostToOwnerThread(Action callback)
    {
        if (_disposed) return;
        if (Environment.CurrentManagedThreadId == _ownerThreadId)
        {
            callback();
            return;
        }
        var registration = _views.FirstOrDefault(view => view.Active && view.Visible);
        if (registration is null)
        {
            callback();
            return;
        }
        registration?.Context.Post(_ =>
        {
            if (!_disposed) callback();
        }, null);
    }

    private void ReplaceDocument(Funscript document, string? path)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        DocumentPath = path;
        History.Reset();
        PublishState(documentChanged: true);
    }

    internal DocumentOperationResult NewDocument(DocumentPromptAnswer answer) => _documents.New(answer);

    internal DocumentOperationResult OpenDocument(string path, DocumentPromptAnswer answer) => _documents.Open(path, answer);

    internal DocumentOperationResult SaveDocument(string? path) => _documents.Save(path);

    internal DocumentAdmission RequestDocumentReplacement() => _documents.RequestReplacement();

    internal DocumentAdmission RequestClose() => _documents.RequestClose();

    internal bool ResolveClose(DocumentPromptAnswer answer) => _documents.ResolveClose(answer);

    private EditorDocumentWorkflow CreateDocumentWorkflow(Func<string, Funscript>? loadDocument,
        Action<Funscript, string>? saveDocument) => new(
        () => Document,
        () => DocumentRevision,
        () => IsDirty,
        ReplaceDocument,
        MarkSavedAtPath,
        loadDocument,
        saveDocument);

    private bool MarkSavedAtPath(string path, long expectedDocumentRevision)
    {
        if (DocumentRevision != expectedDocumentRevision) return false;
        DocumentPath = path;
        History.MarkSaved();
        PublishState();
        return true;
    }

    internal EditorSessionState State => _publishedState ?? PublishState(documentChanged: true);

    internal EditorSessionState PublishState(bool documentChanged = false)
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
            _editing.SelectedActionIndex, History.CanUndo, History.CanRedo, History.IsDirty);
        _playbackGeneration = _playbackWorkflow.Generation;
        var playback = new EditorPlaybackState(_playbackGeneration, _playbackWorkflow.IsConnected,
            _playbackWorkflow.IsPaused, _playbackWorkflow.PositionSeconds, _playbackWorkflow.DurationSeconds,
            _playbackWorkflow.FrameRate, _playbackWorkflow.Speed, _playbackWorkflow.ActivePipe,
            _playbackWorkflow.PendingKeyboardSpeed, _playbackWorkflow.IsTransitioning);
        var commands = new EditorCommandAvailabilityState(
            CanSave: DocumentPath is not null || Document.Actions.Count > 0,
            CanUndo: History.CanUndo,
            CanRedo: History.CanRedo,
            CanTransport: Playback is not null,
            CanSeek: Playback is not null,
            CanChangeSpeed: Playback is not null);

        _publishedState = new EditorSessionState(++_revision, document, selectionHistory, playback, commands);
        foreach (var view in _views.ToArray()) QueueViewState(view, _publishedState);
        return _publishedState;
    }

    private void QueueViewState(ViewRegistration registration, EditorSessionState state)
    {
        if (!registration.Active || !registration.Visible) return;
        registration.Context.Post(_ =>
        {
            if (!registration.Active || !registration.Visible || _disposed
                || state.Revision < registration.LastDeliveredRevision
                || (_publishedState is { } latest && state.Revision < latest.Revision)
                || registration.View.IsDisposed) return;
            registration.LastDeliveredRevision = state.Revision;
            registration.View.RenderState(state);
        }, null);
    }

    private void SetViewVisible(ViewRegistration registration, bool visible)
    {
        if (!registration.Active) return;
        registration.Visible = visible;
        if (visible) QueueViewState(registration, State);
    }

    private void RemoveView(ViewRegistration registration)
    {
        if (!registration.Active) return;
        registration.Active = false;
        _views.Remove(registration);
    }

    internal MpvSession CreatePlayback()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var session = _createPlayback();
        _playbackWorkflow.AdoptSessionForCompatibility(session);
        return session;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _playbackWorkflow.StateChanged -= OnPlaybackWorkflowStateChanged;
        _playbackWorkflow.Dispose();
        foreach (var registration in _views.ToArray()) RemoveView(registration);
        _views.Clear();
        CommandRequested = null;
        PlaybackAttached = null;
        PlaybackDisconnected = null;
        PlaybackFailed = null;
    }
}

internal interface IEditorSessionView
{
    bool IsDisposed { get; }
    void RenderState(EditorSessionState state);
}

internal interface IEditorViewRegistration : IDisposable
{
    void SetVisible(bool visible);
}

internal abstract record EditorCommand;
internal abstract record EditorDocumentCommand(long DocumentRevision) : EditorCommand;
internal sealed record SelectTimelineActionCommand(int? Index, long DocumentRevision) : EditorDocumentCommand(DocumentRevision);
internal sealed record InsertTimelineActionCommand(int At, int Position, bool SelectResult, long DocumentRevision) : EditorDocumentCommand(DocumentRevision);
internal sealed record MoveTimelineActionCommand(int SourceAt, int At, int Position, long DocumentRevision) : EditorDocumentCommand(DocumentRevision);
internal sealed record DeleteTimelineActionCommand(int Index, long DocumentRevision) : EditorDocumentCommand(DocumentRevision);
internal sealed record ReplaceTimelineActionsCommand(IReadOnlyList<FunscriptAction> Actions, long DocumentRevision) : EditorDocumentCommand(DocumentRevision);
internal sealed record UndoTimelineCommand(long DocumentRevision) : EditorDocumentCommand(DocumentRevision);
internal sealed record RedoTimelineCommand(long DocumentRevision) : EditorDocumentCommand(DocumentRevision);
internal abstract record EditorPlaybackCommand(long PlaybackGeneration) : EditorCommand;
internal sealed record SeekPlaybackCommand(double Seconds, long PlaybackGeneration) : EditorPlaybackCommand(PlaybackGeneration);
internal sealed record TogglePlaybackCommand(long PlaybackGeneration) : EditorPlaybackCommand(PlaybackGeneration);
internal sealed record KeypadInputCommand(Keys Key, long PlaybackGeneration) : EditorPlaybackCommand(PlaybackGeneration);
internal sealed record StepPlaybackCommand(double Seconds, bool FrameStep, long PlaybackGeneration) : EditorPlaybackCommand(PlaybackGeneration);
internal sealed record SetPlaybackSpeedCommand(double Speed, long PlaybackGeneration) : EditorPlaybackCommand(PlaybackGeneration);
internal sealed record SetPlaybackDirectionCommand(bool Forward, long PlaybackGeneration) : EditorPlaybackCommand(PlaybackGeneration);
internal sealed record QueueKeyboardSpeedCommand(decimal Speed, long PlaybackGeneration) : EditorPlaybackCommand(PlaybackGeneration);
internal sealed record SetDirectionAndQueueSpeedCommand(bool Forward, decimal Speed, long PlaybackGeneration) : EditorPlaybackCommand(PlaybackGeneration);
internal sealed record LaunchPlaybackCommand(string Executable, string VideoPath, string Pipe, long PlaybackGeneration) : EditorPlaybackCommand(PlaybackGeneration);
internal sealed record AttachPlaybackCommand(string Pipe, long PlaybackGeneration) : EditorPlaybackCommand(PlaybackGeneration);
internal sealed record DetachPlaybackCommand(long PlaybackGeneration) : EditorPlaybackCommand(PlaybackGeneration);
internal sealed record StopPlaybackCommand(long PlaybackGeneration) : EditorPlaybackCommand(PlaybackGeneration);
internal sealed record NavigateTimelineCommand(TimelineNavigationDirection Direction) : EditorCommand;
internal enum TimelineNavigationDirection { Previous, Selected, Next }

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
    double? Speed,
    string? Endpoint,
    decimal? PendingKeyboardSpeed,
    bool IsTransitioning);

internal sealed record EditorCommandAvailabilityState(
    bool CanSave,
    bool CanUndo,
    bool CanRedo,
    bool CanTransport,
    bool CanSeek,
    bool CanChangeSpeed);
