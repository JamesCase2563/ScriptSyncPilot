using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class EditorDocumentWorkflowTests
{
    [TestMethod]
    public void NewAndOpenRequireExplicitDiscardAndFailedOpenPreservesCurrentDocument()
    {
        var initial = Script(new FunscriptAction(0, 10));
        var loaded = Script(new FunscriptAction(0, 20), new FunscriptAction(2000, 80));
        var loadCalls = 0;
        using var application = new EditorApplication(
            createDocument: () => initial,
            loadDocument: path =>
            {
                loadCalls++;
                return path == "broken.funscript"
                    ? throw new InvalidDataException("bad file")
                    : loaded;
            });
        var session = application.CreateSession();
        _ = session.State;
        Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(1000, 50, true, session.DocumentRevision)));

        Assert.AreEqual(DocumentOperationStatus.Cancelled,
            session.NewDocument(DocumentPromptAnswer.KeepEditing).Status);
        Assert.AreSame(initial, session.Document);
        Assert.IsTrue(session.IsDirty);

        Assert.AreEqual(DocumentOperationStatus.Cancelled,
            session.OpenDocument("loaded.funscript", DocumentPromptAnswer.KeepEditing).Status);
        Assert.AreEqual(0, loadCalls, "A declined discard prompt must prevent loading the selected path.");
        Assert.AreSame(initial, session.Document);

        var failed = session.OpenDocument("broken.funscript", DocumentPromptAnswer.DiscardChanges);
        Assert.AreEqual(DocumentOperationStatus.Failed, failed.Status);
        Assert.IsInstanceOfType<InvalidDataException>(failed.Error);
        Assert.AreSame(initial, session.Document);
        Assert.IsNull(session.DocumentPath);
        Assert.IsTrue(session.IsDirty);

        var opened = session.OpenDocument("loaded.funscript", DocumentPromptAnswer.DiscardChanges);
        Assert.IsTrue(opened.Succeeded);
        Assert.AreSame(loaded, session.Document);
        Assert.AreEqual("loaded.funscript", session.DocumentPath);
        Assert.IsFalse(session.IsDirty);

        var created = session.NewDocument(DocumentPromptAnswer.DiscardChanges);
        Assert.IsTrue(created.Succeeded);
        Assert.AreEqual(0, session.Document.Actions.Count);
        Assert.IsNull(session.DocumentPath);
        Assert.IsFalse(session.IsDirty);
    }

    [TestMethod]
    public void SaveAndSaveAsChangePathAndCheckpointOnlyAfterPersistenceSucceeds()
    {
        var document = Script(new FunscriptAction(0, 10));
        var failSave = false;
        string? savedPath = null;
        using var application = new EditorApplication(
            createDocument: () => document,
            saveDocument: (_, path) =>
            {
                if (failSave) throw new IOException("write failed");
                savedPath = path;
            });
        var session = application.CreateSession();
        Assert.IsTrue(session.SaveDocument("original.funscript").Succeeded);
        Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(1000, 50, true, session.DocumentRevision)));

        failSave = true;
        var failed = session.SaveDocument("save-as.funscript");
        Assert.AreEqual(DocumentOperationStatus.Failed, failed.Status);
        Assert.AreEqual("original.funscript", session.DocumentPath);
        Assert.IsTrue(session.IsDirty);

        failSave = false;
        var saved = session.SaveDocument("save-as.funscript");
        Assert.IsTrue(saved.Succeeded);
        Assert.AreEqual("save-as.funscript", savedPath);
        Assert.AreEqual("save-as.funscript", session.DocumentPath);
        Assert.IsFalse(session.IsDirty);
    }

    private static Funscript Script(params FunscriptAction[] actions)
    {
        var script = new Funscript();
        foreach (var action in actions) script.AddOrReplace(action);
        return script;
    }
}
