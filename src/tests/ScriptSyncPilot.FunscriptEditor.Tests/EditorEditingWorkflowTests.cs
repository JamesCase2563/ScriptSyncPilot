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

        Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(1000, 40, true, session.DocumentRevision)));
        CollectionAssert.AreEqual(new[] { new FunscriptAction(0, 10), new FunscriptAction(1000, 40), new FunscriptAction(2000, 90) }, document.Actions.ToArray());
        Assert.IsTrue(session.SaveDocument("checkpoint.funscript").Succeeded);
        Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(1000, 50, true, session.DocumentRevision)));
        Assert.AreEqual(3, document.Actions.Count, "An insert at an existing timestamp replaces that point.");
        CollectionAssert.AreEqual(new[] { new FunscriptAction(0, 10), new FunscriptAction(1000, 50), new FunscriptAction(2000, 90) }, document.Actions.ToArray());
        Assert.IsTrue(session.Dispatch(new UndoTimelineCommand(session.DocumentRevision)));
        Assert.IsFalse(session.IsDirty);
        Assert.IsTrue(session.CanRedo);
        Assert.AreEqual(1, session.SelectedActionIndex);

        Assert.IsFalse(session.Dispatch(new InsertTimelineActionCommand(1000, 40, true, session.DocumentRevision)));
        CollectionAssert.AreEqual(new[] { new FunscriptAction(0, 10), new FunscriptAction(1000, 40), new FunscriptAction(2000, 90) }, document.Actions.ToArray());
        Assert.IsFalse(session.IsDirty);
        Assert.IsTrue(session.CanRedo);
        Assert.AreEqual(1, session.SelectedActionIndex);

        Assert.IsTrue(session.Dispatch(new RedoTimelineCommand(session.DocumentRevision)));
        Assert.AreEqual(new FunscriptAction(1000, 50), document.Actions[1]);
        Assert.IsTrue(session.IsDirty);
    }

    [TestMethod]
    public void MoveAndDeleteMaintainSelectionAndHistorySemantics()
    {
        var document = Script(new(0, 10), new(1000, 50), new(2000, 90));
        using var application = new EditorApplication(createDocument: () => document);
        var session = application.CreateSession();
        _ = session.State;

        Assert.IsTrue(session.Dispatch(new SelectTimelineActionCommand(1, session.DocumentRevision)));
        Assert.IsTrue(session.Dispatch(new MoveTimelineActionCommand(1000, 2500, 60, session.DocumentRevision)));
        CollectionAssert.AreEqual(new[] { new FunscriptAction(0, 10), new FunscriptAction(2000, 90), new FunscriptAction(2500, 60) }, document.Actions.ToArray());
        Assert.AreEqual(2, session.SelectedActionIndex);

        Assert.IsTrue(session.Dispatch(new DeleteTimelineActionCommand(2, session.DocumentRevision)));
        Assert.IsNull(session.SelectedActionIndex);
        Assert.IsTrue(session.Dispatch(new UndoTimelineCommand(session.DocumentRevision)));
        Assert.AreEqual(2, session.SelectedActionIndex);
        Assert.IsTrue(session.Dispatch(new UndoTimelineCommand(session.DocumentRevision)));
        CollectionAssert.AreEqual(new[] { new FunscriptAction(0, 10), new FunscriptAction(1000, 50), new FunscriptAction(2000, 90) }, document.Actions.ToArray());
        Assert.AreEqual(1, session.SelectedActionIndex);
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
        Assert.IsTrue(session.Dispatch(new ReplaceTimelineActionsCommand(inserted, session.DocumentRevision)));
        Assert.AreEqual(1, session.SelectedActionIndex);
        Assert.IsTrue(session.Dispatch(new UndoTimelineCommand(session.DocumentRevision)));
        Assert.IsFalse(session.IsDirty);
        Assert.IsTrue(session.CanRedo);

        Assert.IsFalse(session.Dispatch(new ReplaceTimelineActionsCommand(document.Actions.ToArray(), session.DocumentRevision)));
        Assert.IsFalse(session.IsDirty);
        Assert.IsTrue(session.CanRedo);

        var branch = new FunscriptAction[] { new(0, 10), new(1500, 70), new(2000, 90) };
        Assert.IsTrue(session.Dispatch(new ReplaceTimelineActionsCommand(branch, session.DocumentRevision)));
        Assert.IsFalse(session.CanRedo);
        Assert.IsTrue(session.IsDirty);
        CollectionAssert.AreEqual(branch, document.Actions.ToArray());
    }

    private static Funscript Script(params FunscriptAction[] actions)
    {
        var script = new Funscript();
        foreach (var action in actions) script.AddOrReplace(action);
        return script;
    }
}
