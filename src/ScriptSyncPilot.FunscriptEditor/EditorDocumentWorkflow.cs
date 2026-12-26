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
    private readonly Func<bool> _isDirty;
    private readonly Action<Funscript, string?> _replaceDocument;
    private readonly Action<string> _markSavedAtPath;
    private readonly Func<string, Funscript> _load;
    private readonly Action<Funscript, string> _save;

    public EditorDocumentWorkflow(
        Func<Funscript> getDocument,
        Func<bool> isDirty,
        Action<Funscript, string?> replaceDocument,
        Action<string> markSavedAtPath,
        Func<string, Funscript>? load = null,
        Action<Funscript, string>? save = null)
    {
        _getDocument = getDocument ?? throw new ArgumentNullException(nameof(getDocument));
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

    public DocumentOperationResult Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            _save(_getDocument(), path);
            _markSavedAtPath(path);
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
