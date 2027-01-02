using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.FunscriptEditor;

/// <summary>Applies semantic edits and keeps selection/history aligned with one document.</summary>
internal sealed class EditorEditingWorkflow(Funscript document, ActionHistory history)
{
    public Funscript Document { get; } = document ?? throw new ArgumentNullException(nameof(document));
    public ActionHistory History { get; } = history ?? throw new ArgumentNullException(nameof(history));
    public int? SelectedActionIndex { get; private set; }

    public bool Select(int? index)
    {
        if (index is { } selected && (selected < 0 || selected >= Document.Actions.Count)) index = null;
        if (SelectedActionIndex == index) return false;
        SelectedActionIndex = index;
        return true;
    }

    public bool Insert(int at, int position, bool selectResult)
    {
        if (!IsValidAction(at, position)) return false;
        var before = Document.Actions.ToArray();
        Document.AddOrReplace(new FunscriptAction(at, position));
        var changed = Record(before);
        if (selectResult) SelectedActionIndex = FindIndexAt(at);
        return changed;
    }

    public bool Move(int sourceAt, int targetAt, int position)
    {
        if (!IsValidAction(targetAt, position)) return false;
        var sourceIndex = FindIndexAt(sourceAt);
        if (sourceIndex < 0) return false;
        var destinationIndex = FindIndexAt(targetAt);
        if (destinationIndex >= 0 && destinationIndex != sourceIndex) return false;
        var before = Document.Actions.ToArray();
        var selectedIndex = Document.UpdateAt(sourceIndex, new FunscriptAction(targetAt, position));
        var changed = Record(before);
        SelectedActionIndex = selectedIndex;
        return changed;
    }

    public bool Delete(int index)
    {
        if (index < 0 || index >= Document.Actions.Count) return false;
        var before = Document.Actions.ToArray();
        Document.RemoveAt(index);
        var changed = Record(before);
        SelectedActionIndex = null;
        return changed;
    }

    public bool Replace(IEnumerable<FunscriptAction> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        var before = Document.Actions.ToArray();
        if (!Document.ReplaceActionsAtomically(actions)) return false;
        var edit = ActionEdit.Between(before, Document.Actions);
        History.Record(edit);
        SelectedActionIndex = edit is { Inserted.Count: > 0 } ? edit.Index : null;
        return true;
    }

    public bool Undo()
    {
        if (History.Undo(Document) is not { } applied) return false;
        SelectedActionIndex = applied.Inserted.Count > 0 ? applied.Index : null;
        return true;
    }

    public bool Redo()
    {
        if (History.Redo(Document) is not { } applied) return false;
        SelectedActionIndex = applied.Inserted.Count > 0 ? applied.Index : null;
        return true;
    }

    private bool Record(IReadOnlyList<FunscriptAction> before) => History.Record(ActionEdit.Between(before, Document.Actions));

    private static bool IsValidAction(int at, int position) => at >= 0 && position is >= 0 and <= 100;

    private int FindIndexAt(int at)
    {
        for (var index = 0; index < Document.Actions.Count; index++)
            if (Document.Actions[index].At == at) return index;
        return -1;
    }
}
