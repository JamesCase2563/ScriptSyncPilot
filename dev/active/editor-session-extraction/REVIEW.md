# Code review: Editor session extraction

## Scope

Reviewed the editor-session changes on `issue/87-editor-session-extraction`, covering session composition/state delivery, document and editing workflows, playback workflow/lifecycle, view migration, and associated tests.

## Findings

1. **[P1] Complete application suite is not reliably completable after editor tests enter the run** - A full `dotnet test src/ScriptSyncPilot.slnx --no-restore` run did not complete within 6 minutes after the Common suite passed. A blame-hang run aborted after 100 preceding tests; the sequence then reached `EditorPlaybackWorkflowTests.LaunchUsesPausedOneXDefaultsAndOnlyTerminatesItsOwnedProcess`, reported a `Sequence contains no elements` failure for `host.Started`, and the active test was later `ExternalPlayerIsNeverTerminatedByDetachOrShutdown`.

   **Status: Fixed and verified.** The playback fixture used fixed named-pipe names in launch tests. A collision could make the fake process host fail before recording `Start`. Its async pipe server also captured the test runner's synchronization context while fixture disposal synchronously waited for the server task, which could deadlock after other UI tests ran. The fixture now generates a unique pipe name for every run, uses context-free continuations, and executes workflow test bodies away from the test runner context. Launch and transport semantics and Common `MpvSession` event delivery remain unchanged.

   Post-fix validation completed the full editor suite and the full solution test run successfully. The earlier single editor-suite failure in `MinimalFormTests.CompactPlaybackActionsUseOneSharedMpvSession` was caused by a temporary experiment that changed Common `MpvSession` continuation behavior; that production change was reverted, and the test now passes.

## Validation

- Solution build: passed, 0 warnings/errors.
- Common suite: 100 passed, 0 failed/skipped.
- Editor session focused fixtures: 18 passed, 0 failed/skipped.
- Playback workflow fixture alone: 9 passed, 0 failed/skipped.
- Minimal launch/document pair: 2 passed, 0 failed/skipped.
- `git diff --check origin/issue/87-editor-session-extraction...HEAD`: passed.
- No real mpv player or physical-device trial was performed.

## Post-fix validation

- Full editor suite with a 60-second blame-hang guard: 605 passed, 0 failed/skipped, completed in 30 seconds.
- Full solution test run (`dotnet test src/ScriptSyncPilot.slnx --no-restore -m:1 --verbosity minimal`): Common 100 passed, Editor 605 passed, 0 failed/skipped.
- `git diff --check`: passed.
- Verified again in the current worktree: focused editor-session fixtures passed 18/18; the full editor suite passed 605/605 with a 60-second blame-hang guard; the full solution suite passed 705/705 (Common 100 + Editor 605), 0 failed/skipped.

## M6/M7 code, test, and docs review (2026-12-29)

2. **[P2] A successful Save As incorrectly creates a new document revision** - `EditorApplication.cs:264-278` increments `_documentRevision` whenever `_publishedDocument` is recreated for a path-only snapshot change. `MarkSavedAtPath()` calls `PublishState()` after only changing `DocumentPath`, so successful Save/Save As increments the document revision despite the `Funscript` and actions remaining unchanged. A temporary focused assertion confirmed `Document.Revision` changes from 2 to 3 on Save As. This can invalidate in-progress drag or other edit commands captured against the pre-save revision and creates new document identities for persistence-only updates. `PublishState()` should separate overall snapshot revisions from document content revisions and should not increment `_documentRevision` or `_documentIdentity` for a path/checkpoint-only change.

   **Status: Fixed and verified.** `PublishState()` now recreates a path-only document snapshot while preserving `_documentRevision` and `_documentIdentity`. `EditorDocumentWorkflowTests.SaveAndSaveAsChangePathAndCheckpointOnlyAfterPersistenceSucceeds` asserts that Save As preserves document revision and identity. The focused test passes.

3. **[P2] Shutdown or disposal during an attach reports a stale attachment failure** - `EditorPlaybackWorkflow.cs:181-185` reports `Could not attach` whenever `AttachAsync` throws, before checking whether the attach lifetime or playback generation is obsolete. A controlled test blocked `AttachAsync`, invoked `Shutdown()`, and released the blocked adapter; the canceled attach produced one stale `Failed` event. This can surface an error after the user has intentionally shut down or disposed the player workflow. The catch should first check that the adapter attempt is still current and that the lifetime or generation is not canceled, then report and clean up only current failures.

   **Status: Fixed and verified.** `AttachCoreAsync` now disposes the failed adapter attempt, but reports and cleans up only when the attempt is still current and the lifetime is not canceled. `EditorPlaybackWorkflowTests.ShutdownDuringAttachDoesNotReportStaleAttachmentFailure` verifies that shutdown during a blocked attach produces no stale failure event. The focused test passes.

**Validation for this update:** The solution build passed with 0 warnings/errors and `git diff --check` passed. Both permanent focused regressions pass: Save As preserves document revision/identity, and shutdown during attach suppresses stale attachment failure. The final full solution suite passed 707/707 tests (Common 100 + application 607), 0 failed/skipped. No real mpv/player trial was performed. The permanent architecture and M6 audit were reviewed for consistency; no documentation-only defect was found.
