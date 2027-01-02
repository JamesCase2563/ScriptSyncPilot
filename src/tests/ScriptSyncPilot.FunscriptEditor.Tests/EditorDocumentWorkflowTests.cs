using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;
using ScriptSyncPilot.FunscriptEditor;
using System.Text.Json;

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
        Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(1000, 50, true, session.State.Document.Revision)));
        var dirtyActions = session.State.Document.Actions.ToArray();

        Assert.AreEqual(DocumentOperationStatus.Cancelled,
            session.NewDocument(DocumentPromptAnswer.KeepEditing).Status);
        CollectionAssert.AreEqual(dirtyActions, session.State.Document.Actions.ToArray());
        Assert.IsTrue(session.State.SelectionHistory.IsDirty);

        Assert.AreEqual(DocumentOperationStatus.Cancelled,
            session.OpenDocument("loaded.funscript", DocumentPromptAnswer.KeepEditing).Status);
        Assert.AreEqual(0, loadCalls, "A declined discard prompt must prevent loading the selected path.");
        CollectionAssert.AreEqual(dirtyActions, session.State.Document.Actions.ToArray());

        var failed = session.OpenDocument("broken.funscript", DocumentPromptAnswer.DiscardChanges);
        Assert.AreEqual(DocumentOperationStatus.Failed, failed.Status);
        Assert.IsInstanceOfType<InvalidDataException>(failed.Error);
        CollectionAssert.AreEqual(dirtyActions, session.State.Document.Actions.ToArray());
        Assert.IsNull(session.State.Document.Path);
        Assert.IsTrue(session.State.SelectionHistory.IsDirty);

        var opened = session.OpenDocument("loaded.funscript", DocumentPromptAnswer.DiscardChanges);
        Assert.IsTrue(opened.Succeeded);
        CollectionAssert.AreEqual(loaded.Actions.ToArray(), session.State.Document.Actions.ToArray());
        Assert.AreEqual("loaded.funscript", session.State.Document.Path);
        Assert.IsFalse(session.State.SelectionHistory.IsDirty);

        var created = session.NewDocument(DocumentPromptAnswer.DiscardChanges);
        Assert.IsTrue(created.Succeeded);
        Assert.AreEqual(0, session.State.Document.Actions.Count);
        Assert.IsNull(session.State.Document.Path);
        Assert.IsFalse(session.State.SelectionHistory.IsDirty);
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
        Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(1000, 50, true, session.State.Document.Revision)));

        var cancelled = session.SaveDocument(null);
        Assert.AreEqual(DocumentOperationStatus.Cancelled, cancelled.Status);
        Assert.AreEqual("original.funscript", session.State.Document.Path);
        Assert.IsTrue(session.State.SelectionHistory.IsDirty);

        failSave = true;
        var failed = session.SaveDocument("save-as.funscript");
        Assert.AreEqual(DocumentOperationStatus.Failed, failed.Status);
        Assert.AreEqual("original.funscript", session.State.Document.Path);
        Assert.IsTrue(session.State.SelectionHistory.IsDirty);

        failSave = false;
        var revisionBeforeSaveAs = session.State.Document.Revision;
        var identityBeforeSaveAs = session.State.Document.Identity;
        var saved = session.SaveDocument("save-as.funscript");
        Assert.IsTrue(saved.Succeeded);
        Assert.AreEqual(revisionBeforeSaveAs, session.State.Document.Revision);
        Assert.AreEqual(identityBeforeSaveAs, session.State.Document.Identity);
        Assert.AreEqual("save-as.funscript", savedPath);
        Assert.AreEqual("save-as.funscript", session.State.Document.Path);
        Assert.IsFalse(session.State.SelectionHistory.IsDirty);
    }

    [TestMethod]
    public void SaveDoesNotMarkANewerRevisionSavedAndCanBeRetried()
    {
        var document = Script(new FunscriptAction(0, 10));
        EditorSession? session = null;
        FunscriptAction[]? persistedActions = null;
        var mutateDuringSave = true;
        using var application = new EditorApplication(
            createDocument: () => document,
            saveDocument: (savedDocument, _) =>
            {
                persistedActions = savedDocument.Actions.ToArray();
                if (!mutateDuringSave) return;
                mutateDuringSave = false;
                Assert.IsTrue(session!.Dispatch(new InsertTimelineActionCommand(
                    2000, 80, true, session.State.Document.Revision)));
            });
        session = application.CreateSession();
        Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(1000, 50, true, session.State.Document.Revision)));

        var staleSave = session.SaveDocument("script.funscript");
        Assert.AreEqual(DocumentOperationStatus.Stale, staleSave.Status);
        CollectionAssert.AreEqual(new[] { new FunscriptAction(0, 10), new FunscriptAction(1000, 50) }, persistedActions);
        Assert.AreEqual(3, document.Actions.Count);
        Assert.IsNull(session.State.Document.Path);
        Assert.IsTrue(session.State.SelectionHistory.IsDirty);

        var retriedSave = session.SaveDocument("script.funscript");
        Assert.IsTrue(retriedSave.Succeeded);
        CollectionAssert.AreEqual(document.Actions.ToArray(), persistedActions);
        Assert.AreEqual("script.funscript", session.State.Document.Path);
        Assert.IsFalse(session.State.SelectionHistory.IsDirty);
    }

    [TestMethod]
    public void WorkflowRoundTripKeepsEmptyDocumentAndUnknownJsonProperties()
    {
        const string json = """
            { "version": "1.0", "metadata": { "title": "preserve" }, "custom": { "enabled": true }, "actions": [] }
            """;
        var directory = Path.Combine(Path.GetTempPath(), $"ScriptSyncPilot-document-workflow-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var inputPath = Path.Combine(directory, "input.funscript");
        var outputPath = Path.Combine(directory, "output.funscript");
        File.WriteAllText(inputPath, json);

        try
        {
            using var application = new EditorApplication();
            var session = application.CreateSession();
            Assert.IsTrue(session.OpenDocument(inputPath, DocumentPromptAnswer.DiscardChanges).Succeeded);
            Assert.AreEqual(0, session.State.Document.Actions.Count);
            Assert.IsFalse(session.State.SelectionHistory.IsDirty);
            Assert.IsTrue(session.SaveDocument(outputPath).Succeeded);

            using var saved = JsonDocument.Parse(File.ReadAllText(outputPath));
            Assert.AreEqual("1.0", saved.RootElement.GetProperty("version").GetString());
            Assert.AreEqual("preserve", saved.RootElement.GetProperty("metadata").GetProperty("title").GetString());
            Assert.IsTrue(saved.RootElement.GetProperty("custom").GetProperty("enabled").GetBoolean());
            Assert.AreEqual(0, saved.RootElement.GetProperty("actions").GetArrayLength());
            Assert.AreEqual(outputPath, session.State.Document.Path);
            Assert.IsFalse(session.State.SelectionHistory.IsDirty);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void ReplacementAndCloseAdmissionReportDiscardNeedWithoutChangingSession()
    {
        var document = Script(new FunscriptAction(0, 10));
        using var application = new EditorApplication(createDocument: () => document);
        var session = application.CreateSession();
        _ = session.State;

        Assert.AreEqual(DocumentAdmission.Ready, session.RequestDocumentReplacement());
        Assert.AreEqual(DocumentAdmission.Ready, session.RequestClose());
        Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(1000, 50, true, session.State.Document.Revision)));
        Assert.AreEqual(DocumentAdmission.RequiresDiscardConfirmation, session.RequestDocumentReplacement());
        Assert.AreEqual(DocumentAdmission.RequiresDiscardConfirmation, session.RequestClose());

        Assert.IsFalse(session.ResolveClose(DocumentPromptAnswer.KeepEditing));
        Assert.IsTrue(session.State.SelectionHistory.IsDirty);
        Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(2000, 80, true, session.State.Document.Revision)),
            "Canceling close leaves the session active for further edits.");
        Assert.IsTrue(session.ResolveClose(DocumentPromptAnswer.DiscardChanges));
    }

    private static Funscript Script(params FunscriptAction[] actions)
    {
        var script = new Funscript();
        foreach (var action in actions) script.AddOrReplace(action);
        return script;
    }
}
