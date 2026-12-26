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

        var cancelled = session.SaveDocument(null);
        Assert.AreEqual(DocumentOperationStatus.Cancelled, cancelled.Status);
        Assert.AreEqual("original.funscript", session.DocumentPath);
        Assert.IsTrue(session.IsDirty);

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
                    2000, 80, true, session.DocumentRevision)));
            });
        session = application.CreateSession();
        Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(1000, 50, true, session.DocumentRevision)));

        var staleSave = session.SaveDocument("script.funscript");
        Assert.AreEqual(DocumentOperationStatus.Stale, staleSave.Status);
        CollectionAssert.AreEqual(new[] { new FunscriptAction(0, 10), new FunscriptAction(1000, 50) }, persistedActions);
        Assert.AreEqual(3, document.Actions.Count);
        Assert.IsNull(session.DocumentPath);
        Assert.IsTrue(session.IsDirty);

        var retriedSave = session.SaveDocument("script.funscript");
        Assert.IsTrue(retriedSave.Succeeded);
        CollectionAssert.AreEqual(document.Actions.ToArray(), persistedActions);
        Assert.AreEqual("script.funscript", session.DocumentPath);
        Assert.IsFalse(session.IsDirty);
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
            Assert.AreEqual(0, session.Document.Actions.Count);
            Assert.IsFalse(session.IsDirty);
            Assert.IsTrue(session.SaveDocument(outputPath).Succeeded);

            using var saved = JsonDocument.Parse(File.ReadAllText(outputPath));
            Assert.AreEqual("1.0", saved.RootElement.GetProperty("version").GetString());
            Assert.AreEqual("preserve", saved.RootElement.GetProperty("metadata").GetProperty("title").GetString());
            Assert.IsTrue(saved.RootElement.GetProperty("custom").GetProperty("enabled").GetBoolean());
            Assert.AreEqual(0, saved.RootElement.GetProperty("actions").GetArrayLength());
            Assert.AreEqual(outputPath, session.DocumentPath);
            Assert.IsFalse(session.IsDirty);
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
        Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(1000, 50, true, session.DocumentRevision)));
        Assert.AreEqual(DocumentAdmission.RequiresDiscardConfirmation, session.RequestDocumentReplacement());
        Assert.AreEqual(DocumentAdmission.RequiresDiscardConfirmation, session.RequestClose());

        Assert.IsFalse(session.ResolveClose(DocumentPromptAnswer.KeepEditing));
        Assert.IsTrue(session.IsDirty);
        Assert.IsTrue(session.Dispatch(new InsertTimelineActionCommand(2000, 80, true, session.DocumentRevision)),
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
