using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class EditorEditingWorkflowTests
{
    [TestMethod]
    public void InsertNoOpPreservesRedoAndSavedCheckpoint()
    {
        var document = Script(new(0, 10), new(2000, 90));
        using var application = new EditorApplication(createDocument: () => document, saveDocument: (_, _) => { });
        var session = application.CreateSession();
        _ = session.State;

        Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(1000, 40, true, session.State.Document.Revision)));
        CollectionAssert.AreEqual(new[] { new FunscriptAction(0, 10), new FunscriptAction(1000, 40), new FunscriptAction(2000, 90) }, document.Actions.ToArray());
        Assert.IsTrue(session.SaveDocument("checkpoint.funscript").Succeeded);
        Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(1000, 50, true, session.State.Document.Revision)));
        Assert.AreEqual(3, document.Actions.Count, "An insert at an existing timestamp replaces that point.");
        CollectionAssert.AreEqual(new[] { new FunscriptAction(0, 10), new FunscriptAction(1000, 50), new FunscriptAction(2000, 90) }, document.Actions.ToArray());
        Assert.IsTrue(session.Dispatch(new UndoTimelineCommand(session.State.Document.Revision)));
        Assert.IsFalse(session.State.SelectionHistory.IsDirty);
        Assert.IsTrue(session.State.SelectionHistory.CanRedo);
        Assert.AreEqual(1, session.State.SelectionHistory.SelectedActionIndex);

        Assert.IsFalse(session.Dispatch(new InsertTimelineActionCommand(1000, 40, true, session.State.Document.Revision)));
        CollectionAssert.AreEqual(new[] { new FunscriptAction(0, 10), new FunscriptAction(1000, 40), new FunscriptAction(2000, 90) }, document.Actions.ToArray());
        Assert.IsFalse(session.State.SelectionHistory.IsDirty);
        Assert.IsTrue(session.State.SelectionHistory.CanRedo);
        Assert.AreEqual(1, session.State.SelectionHistory.SelectedActionIndex);

        Assert.IsTrue(session.Dispatch(new RedoTimelineCommand(session.State.Document.Revision)));
        Assert.AreEqual(new FunscriptAction(1000, 50), document.Actions[1]);
        Assert.IsTrue(session.State.SelectionHistory.IsDirty);
    }

    [TestMethod]
    public void MoveAndDeleteMaintainSelectionAndHistorySemantics()
    {
        var document = Script(new(0, 10), new(1000, 50), new(2000, 90));
        using var application = new EditorApplication(createDocument: () => document);
        var session = application.CreateSession();
        _ = session.State;

        Assert.IsTrue(session.Dispatch(new SelectTimelineActionCommand(1, session.State.Document.Revision)));
        Assert.IsTrue(session.Dispatch(new MoveTimelineActionCommand(1000, 2500, 60, session.State.Document.Revision)));
        CollectionAssert.AreEqual(new[] { new FunscriptAction(0, 10), new FunscriptAction(2000, 90), new FunscriptAction(2500, 60) }, document.Actions.ToArray());
        Assert.AreEqual(2, session.State.SelectionHistory.SelectedActionIndex);

        Assert.IsTrue(session.Dispatch(new DeleteTimelineActionCommand(2, session.State.Document.Revision)));
        Assert.IsNull(session.State.SelectionHistory.SelectedActionIndex);
        Assert.IsTrue(session.Dispatch(new UndoTimelineCommand(session.State.Document.Revision)));
        Assert.AreEqual(2, session.State.SelectionHistory.SelectedActionIndex);
        Assert.IsTrue(session.Dispatch(new UndoTimelineCommand(session.State.Document.Revision)));
        CollectionAssert.AreEqual(new[] { new FunscriptAction(0, 10), new FunscriptAction(1000, 50), new FunscriptAction(2000, 90) }, document.Actions.ToArray());
        Assert.AreEqual(1, session.State.SelectionHistory.SelectedActionIndex);
    }

    [TestMethod]
    public void ReplaceIsAtomicAndNoOpLeavesRedoAndDirtyStateAlone()
    {
        var document = Script(new(0, 10), new(2000, 90));
        using var application = new EditorApplication(createDocument: () => document, saveDocument: (_, _) => { });
        var session = application.CreateSession();
        _ = session.State;
        var inserted = new FunscriptAction[] { new(0, 10), new(1000, 50), new(2000, 90) };

        Assert.IsTrue(session.SaveDocument("checkpoint.funscript").Succeeded);
        Assert.IsTrue(session.Dispatch(new ReplaceTimelineActionsCommand(inserted, session.State.Document.Revision)));
        Assert.AreEqual(1, session.State.SelectionHistory.SelectedActionIndex);
        Assert.IsTrue(session.Dispatch(new UndoTimelineCommand(session.State.Document.Revision)));
        Assert.IsFalse(session.State.SelectionHistory.IsDirty);
        Assert.IsTrue(session.State.SelectionHistory.CanRedo);

        Assert.IsFalse(session.Dispatch(new ReplaceTimelineActionsCommand(document.Actions.ToArray(), session.State.Document.Revision)));
        Assert.IsFalse(session.State.SelectionHistory.IsDirty);
        Assert.IsTrue(session.State.SelectionHistory.CanRedo);

        var branch = new FunscriptAction[] { new(0, 10), new(1500, 70), new(2000, 90) };
        Assert.IsTrue(session.Dispatch(new ReplaceTimelineActionsCommand(branch, session.State.Document.Revision)));
        Assert.IsFalse(session.State.SelectionHistory.CanRedo);
        Assert.IsTrue(session.State.SelectionHistory.IsDirty);
        CollectionAssert.AreEqual(branch, document.Actions.ToArray());
    }

    private static Funscript Script(params FunscriptAction[] actions)
    {
        var script = new Funscript();
        foreach (var action in actions) script.AddOrReplace(action);
        return script;
    }
}
