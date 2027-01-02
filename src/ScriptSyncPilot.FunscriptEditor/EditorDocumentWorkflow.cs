using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.FunscriptEditor;

internal enum DocumentPromptAnswer
{
    KeepEditing,
    DiscardChanges,
}

internal enum DocumentOperationStatus
{
    Completed,
    Cancelled,
    Failed,
    Stale,
}

internal enum DocumentAdmission
{
    Ready,
    RequiresDiscardConfirmation,
}

internal sealed record DocumentOperationResult(DocumentOperationStatus Status, Exception? Error = null)
{
    public bool Succeeded => Status == DocumentOperationStatus.Completed;
}

/// <summary>Applies document transitions from explicit paths and prompt answers.</summary>
internal sealed class EditorDocumentWorkflow
{
    private readonly Func<Funscript> _getDocument;
    private readonly Func<long> _getDocumentRevision;
    private readonly Func<bool> _isDirty;
    private readonly Action<Funscript, string?> _replaceDocument;
    private readonly Func<string, long, bool> _markSavedAtPath;
    private readonly Func<string, Funscript> _load;
    private readonly Action<Funscript, string> _save;

    public EditorDocumentWorkflow(
        Func<Funscript> getDocument,
        Func<long> getDocumentRevision,
        Func<bool> isDirty,
        Action<Funscript, string?> replaceDocument,
        Func<string, long, bool> markSavedAtPath,
        Func<string, Funscript>? load = null,
        Action<Funscript, string>? save = null)
    {
        _getDocument = getDocument ?? throw new ArgumentNullException(nameof(getDocument));
        _getDocumentRevision = getDocumentRevision ?? throw new ArgumentNullException(nameof(getDocumentRevision));
        _isDirty = isDirty ?? throw new ArgumentNullException(nameof(isDirty));
        _replaceDocument = replaceDocument ?? throw new ArgumentNullException(nameof(replaceDocument));
        _markSavedAtPath = markSavedAtPath ?? throw new ArgumentNullException(nameof(markSavedAtPath));
        _load = load ?? Funscript.Load;
        _save = save ?? ((document, path) => document.Save(path));
    }

    public DocumentOperationResult New(DocumentPromptAnswer answer)
    {
        if (!MayReplace(answer)) return new(DocumentOperationStatus.Cancelled);
        _replaceDocument(new Funscript(), null);
        return new(DocumentOperationStatus.Completed);
    }

    public DocumentAdmission RequestReplacement() =>
        _isDirty() ? DocumentAdmission.RequiresDiscardConfirmation : DocumentAdmission.Ready;

    public DocumentAdmission RequestClose() =>
        _isDirty() ? DocumentAdmission.RequiresDiscardConfirmation : DocumentAdmission.Ready;

    public bool ResolveClose(DocumentPromptAnswer answer) =>
        !_isDirty() || answer == DocumentPromptAnswer.DiscardChanges;

    public DocumentOperationResult Open(string path, DocumentPromptAnswer answer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!MayReplace(answer)) return new(DocumentOperationStatus.Cancelled);

        try
        {
            var candidate = _load(path);
            _replaceDocument(candidate, path);
            return new(DocumentOperationStatus.Completed);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new(DocumentOperationStatus.Failed, ex);
        }
    }

    public DocumentOperationResult Save(string? path)
    {
        if (path is null) return new(DocumentOperationStatus.Cancelled);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            var document = _getDocument();
            var revision = _getDocumentRevision();
            _save(document, path);
            if (!_markSavedAtPath(path, revision)) return new(DocumentOperationStatus.Stale);
            return new(DocumentOperationStatus.Completed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(DocumentOperationStatus.Failed, ex);
        }
    }

    private bool MayReplace(DocumentPromptAnswer answer) =>
        !_isDirty() || answer == DocumentPromptAnswer.DiscardChanges;
}
