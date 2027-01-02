# FunscriptEditor session extraction verification

Updated: 2026-12-30. Issue: [#87](https://github.com/JamesCase2563/ScriptSyncPilot/issues/87).

Current status: M1–M7 implementation and verification are complete. M7.1 records the full solution build and both complete test projects; M7.2 records the user-reported manual GUI/player checks and remaining limits. See the [M7.1 results](#m71-full-build-and-test-verification---2026-12-29), [M7.2 results](#m72-manual-gui-and-player-check-status---2026-12-30), [manual verification checklist](manual-verification.md), and [plan](PLAN.md).

## M1.4 clean Debug baseline - 2026-12-22

Starting revision: `c2d7dcbdf94ba3a96aadbafafa1b20fbebf900c2` on `issue/87-editor-session-extraction`. The worktree was clean before the baseline run. No source or test changes were made for this run.

| Check | Result |
| --- | --- |
| Full solution Debug build | Passed; all projects up to date for restore; 0 warnings, 0 errors; 23.69 s |
| Complete Common test project | 100 passed; 0 failed, 0 skipped; 5 s |
| Complete FunscriptEditor test project (includes both applications) | 591 passed; 0 failed, 0 skipped; 31 s |
| Combined test count | 691 passed; 0 failed, 0 skipped |
| Retries or environment failures | None; all commands passed on first attempt |

Commands from repository root:

```powershell
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal
```

Environment: Windows x64, OS version 10.0.26300; .NET SDK 11.0.100 and MSBuild 18.12.2; projects target .NET 10. No `global.json` is present. Installed .NET 10 and Windows Desktop runtimes allowed the Windows-targeted test assembly to run. Tests ran against the binaries produced by the successful Debug solution build. No real mpv GUI/player trial was part of this baseline.

## M1.5 behavior characterization - 2026-12-22

The following contracts were traced in the pre-migration MainForm/TimelineControl/Common code and checked against the existing focused tests. This records current behavior, not desired behavior. Test gaps are called out rather than treating source inspection as runtime verification.

| Area | Current observed contract | Existing evidence / limitation |
| --- | --- | --- |
| Insert | `Funscript.AddOrReplace` keeps actions time-sorted and replaces an action at the same timestamp. Timeline insertion clamps/rounds playhead to duration, validates 0–100, and selects the affected timestamp. An identical replacement yields no ActionEdit and does not record history. | `NumericPositionEntryTests` covers key decoding/routing, timestamp replacement, range/playhead handling and no-op redo. Common Funscript/ActionHistory tests cover sorted replacement and null edits. |
| Move and delete | Drag edits the live action list with `UpdateAt`, clamped between adjacent timestamps (at least 1 ms separation); `_dragBefore` preserves the original list and mouse-up records the completed drag as one delta. Delete removes only the selected index and clears selection/drag state. | `NumericPositionEntryTests` covers drag completion and delete-during-drag; Common tests cover reorder, delta undo/redo. No separate multi-point/group-selection feature exists; “group” currently means one completed drag or one atomic multi-action replacement is one undo entry. |
| Selection | Timeline owns an index. Mouse hit selects; move reindexes; insertion selects the edited point; delete clears it; undo/redo select the first inserted action when present, otherwise clear selection. Document load resets selection. Previous/next are strict relative to playhead, do not wrap, and selected navigation is a no-op without a valid selection. | `TimelineNavigationTests` and `NumericPositionEntryTests` cover navigation and input behavior. Selection currently depends on view-owned indices and is not independently tested through a headless document service. |
| No-op and redo | `ActionEdit.Between` returns null for equal action lists. `ActionHistory.Record(null)` does nothing, preserving redo and the saved checkpoint. A real new edit pushes one delta and clears redo. Saved-state IDs are not reused, so branching to an equal-looking action list does not falsely become clean. | Common `ActionHistoryTests`; editor no-op insertion and pattern-plan candidate tests. |
| Pattern | Dialog preview regenerates against current actions. MainForm resolves conflicts through PatternInsertionPlan: Stop inserts the generated prefix before the first interior conflict; Replace removes interior actions; Merge retains existing values or uses generated values at interior timestamp collisions. Existing actions at section endpoints are preserved. MainForm atomically replaces the action list, records one delta, and leaves dirty/history unchanged on no-op. | Common PatternGenerator/PatternInsertionPlan tests cover candidate generation, collisions, boundaries, policies and no-op. No editor-level test currently pins the full dialog-to-commit workflow, persisted-choice behavior, or one-history-entry integration. |
| New/Open/cancel | New and Open first ask to discard when dirty. Declining leaves current script/path/history and existing file bytes unchanged. Canceling the Open dialog makes no document change. A missing saved startup path is skipped. Open loads a candidate before assigning `_script`/path, so handled read/parse errors leave current document intact; empty scripts are valid. | `UserFilePreservationTests` has one direct cancel-discard regression (it invokes private MainForm methods by reflection). Common Funscript tests cover empty/invalid load and metadata preservation. No focused editor tests for canceled Open dialog, Open failure retaining the current document/path, or saved-path startup behavior were found. |
| Save/Save As/failure | Save As (or Save on untitled) asks for a path; cancel returns without mutation. Save writes through Common's staged/atomic Funscript.Save. Only after success does MainForm update path and mark history saved. I/O/authorization failure is shown and leaves path/checkpoint unchanged. Form close prompts if dirty; decline cancels close before settings save or playback shutdown. Accepted close best-effort saves EditorSettings, removes the wheel filter and shuts down playback. | Common Funscript tests cover serialization, unknown properties and atomic candidate behavior, but the scan found no editor regression for Save/Save As chooser cancellation, failed save preserving the dirty checkpoint/path, or settings-save-on-close. These are source-characterized and need explicit tests during M4. |
| Launch/attach ownership | Launch replaces current playback under `_playbackTransitionGate`, starts configured mpv with a generated pipe, paused and at 1x, and records its Process/pipe as owned before attach. AttachExisting preserves the owned process only when the requested pipe matches its owned pipe; otherwise it shuts down/terminates the previous owned process and attaches to the selected external pipe. Explicit detach disposes IPC but does not kill the owned process. Form close and default shutdown terminate a still-running owned process; external processes are never killed. Failed attach invokes shutdown for the captured lifetime/session. | `MpvSessionReplacementTests` and `PlaybackSpeedCommandTests` cover stale callbacks, pending seeks and speed ordering, but no editor test launches a real process or asserts owned-versus-external kill behavior. This ownership trace is source-only; manual mpv confirmation remains later integration work. |
| Transport and shutdown | Every attach gets an MpvSession and lifetime CTS; transition operations serialize on a semaphore. Seek generations and captured session references suppress obsolete completions. Paused absolute seeks are queried/retried for a bounded period; relative/frame steps align the paused cursor after delay. Shutdown cancels lifetime, disposes IPC, clears pending seek/session state, resets timeline media observations and only kills a process when the caller requests owned-process termination. | Focused editor playback tests cover the pending-seek generation/tolerance and queued stale UI observations; Common MpvSession tests cover IPC commands, attach cancellation and dispose. Editor-owned process launch/cleanup and form-close ordering lack an isolated deterministic test seam. No real mpv trial was run. |

Focused commands and results:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --filter "FullyQualifiedName~NumericPositionEntryTests|FullyQualifiedName~TimelineNavigationTests|FullyQualifiedName~UserFilePreservationTests|FullyQualifiedName~MpvSessionReplacementTests|FullyQualifiedName~PlaybackSpeedCommandTests" --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --filter "FullyQualifiedName~FunscriptTests|FullyQualifiedName~ActionHistoryTests|FullyQualifiedName~PatternGeneratorTests|FullyQualifiedName~PatternInsertionPlanTests|FullyQualifiedName~MpvSessionTests" --verbosity minimal
```

Results: 50 editor tests passed, 0 failed/skipped; 97 Common tests passed, 0 failed/skipped. Both commands passed on first attempt. The other 3 Common tests are outside these targeted class filters; this is not a replacement for the complete baseline above.

## Acceptance evidence map

| Requirement | Evidence to record |
| --- | --- |
| One shared editor session/document/history and no form-owned application truth | Session and view-boundary tests; source audit of MainForm and TimelineControl |
| Edit commands preserve existing behavior | Headless tests for insert, move, delete, group/replace, selection, timestamp collision, no-op, undo/redo, redo invalidation, and completed-drag grouping |
| Pattern insertion preserves planning and commit behavior | Tests for Stop/Replace/Merge candidate construction, boundaries, selection, one history entry, no-op, and persisted dialog preferences |
| Document workflows preserve compatibility and failure behavior | Tests for new/open/save/save-as, empty scripts, unknown JSON properties, cancellation, failed/atomic save, path/checkpoint behavior, and unsaved-change prompts |
| Playback preserves transport and ownership behavior | Controlled-session tests for launch/attach/detach, pause/seek/speed ordering, stale callbacks, cancellation, external versus editor-owned mpv cleanup, and shutdown |
| Views stay presentation/input adapters | Source audit and UI tests showing snapshots render without mutating session state; commands carry explicit semantic inputs |
| Full integration | Complete solution build and full Common and FunscriptEditor test suites |
| Manual interaction | GUI/mpv trial with exact environment and results; unavailable external-player scenarios marked not run |

## Baseline (M1 pending)

Record the starting commit/branch and clean/dirty worktree. Run and record actual output for:

```powershell
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal
git diff --check
```

Results: pending. Do not infer counts from earlier HandySync extraction runs; record this branch's actual baseline.

## Implementation evidence

No implementation verification has been run or claimed yet. Add dated sections per milestone with changed boundary, exact command, actual pass/fail/skip counts, and relevant TRX/artifact locations. Preserve delayed transport, stale-session, cancellation and failure-path coverage.

## M2.1 session composition - 2026-12-23

Added `EditorApplication` as the one-session composition root and `EditorSession` as the owner of the editor document, path, shared `ActionHistory`, and optional mpv connection. Document, history and playback factories are injectable; playback remains lazy until attachment. Production startup creates the application/session once and passes the session into `MainForm`; the timeline uses the session history and document. Session disposal is idempotent and disposes its current playback connection.

Verification command:

```powershell
dotnet build src/ScriptSyncPilot.FunscriptEditor/ScriptSyncPilot.FunscriptEditor.csproj --no-restore -m:1 --verbosity minimal
```

Result: passed; 0 warnings, 0 errors. No tests were run for this change. Headless tests can supply document/history/playback factories through `EditorApplication`; dispatcher injection and published-state delivery remain M2.2 work.

## M2.2 versioned published state - 2026-12-23

Added immutable `EditorSessionState` projections with a monotonically increasing session revision and separate document revision/identity. The document payload is copied to a read-only action collection and reused across playback-only publications. Snapshots include path, logical selection index, undo/redo/dirty state, playback observations/generation, and command availability. `MainForm` and `TimelineControl` render the published projection; each ignores snapshots older than the last rendered revision. Timeline drawing reads the immutable published action payload. Existing edit gestures still use the legacy mutation path pending M3; they cannot mutate or replace a published snapshot.

Verification command:

```powershell
dotnet build src/ScriptSyncPilot.FunscriptEditor/ScriptSyncPilot.FunscriptEditor.csproj --no-restore -m:1 --verbosity minimal
git diff --check
```

Result: build passed with 0 warnings and 0 errors; `git diff --check` passed. No tests were run. UI-thread dispatch and registered-view lifetime control remain M2.3 work.

## M2.3 view registration and command delivery - 2026-12-23

Registered `MainForm` and `TimelineControl` independently with their shared `EditorSession`. Each registration captures a UI synchronization context, receives queued snapshots on that context, can pause delivery while hidden, and is removed on disposal. Delivery drops snapshots older than either the latest session revision or the view's last delivered revision. Added typed timeline/playback commands; playback commands carry the playback generation and are rejected after detach or replacement. Existing asynchronous mpv completions continue to validate captured session identity/generation before updating controls.

Verification commands:

```powershell
dotnet build src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal
git diff --check
```

Result: test project compiled successfully with 0 warnings and 0 errors; `git diff --check` passed. Tests were not executed.

## M2.4 timeline presentation boundary - 2026-12-25

Confirmed pixel/time conversion, hit testing, zoom, pan, follow anchoring, hover, and gesture preview remain in `TimelineControl`. Session snapshots carry actions and logical selection only; the timeline owns viewport and pointer geometry. Updated timeline painting to use its transient live action preview while a drag is in progress, then return to the immutable published document after mouse-up commits the gesture. This preserves preview rendering without publishing a partial document revision.

Verification commands:

```powershell
dotnet build src/ScriptSyncPilot.FunscriptEditor/ScriptSyncPilot.FunscriptEditor.csproj --no-restore -m:1 --verbosity minimal
git diff --check
```

Result: build passed with 0 warnings and 0 errors; `git diff --check` passed. Tests were not run.

## M2.5 multiple and hidden view check - 2026-12-25

Added a headless session-registration regression with multiple views, including one hidden view. It verifies the application rejects a second session, document/history factories run once, registering and revealing views shares the same immutable document payload, stale and hidden/disposed callbacks are dropped, no mpv factory is called, and one dispatched command invokes one handler. A source scan of `src/ScriptSyncPilot.FunscriptEditor` found no timer construction; views add no timers or command handlers during registration.

Verification command:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~EditorSessionViewRegistrationTests" --verbosity minimal
```

Result: 1 passed, 0 failed, 0 skipped. The editor and test project compiled as part of the test command.

## M3.1 session editing commands - 2026-12-25

Added `EditorEditingWorkflow` around the existing Common `Funscript` and session-owned `ActionHistory`. It owns logical selection and applies insert, move, delete, and atomic replace commands. Commands carry the document revision and stale inputs are rejected. In the production path, TimelineControl now sends semantic commands; point movement uses a local action-list preview and commits one move on mouse-up. Canceling a gesture discards its preview, and document revision changes cancel an in-progress gesture. New/Open replace the workflow's document reference and reset selection while retaining the shared history object. Existing timeline-only test entry points remain as a temporary adapter until M3.4 migrates them.

Verification command:

```powershell
dotnet build src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal
```

Result: build passed with 0 warnings and 0 errors. Tests were not run.

## M3.2 session history authority - 2026-12-25

Moved production undo/redo through version-checked session commands and the session editing workflow. The session now owns reset and mark-saved operations; New/Open reset the shared history through `ReplaceDocument`, Save marks the checkpoint through `MarkSaved`, and dirty/undo/redo decisions read session-owned history. `TimelineControl` retains only compatibility history paths for standalone control tests; its production undo/redo path dispatches session commands. A completed drag is previewed locally and commits one move command on mouse-up.

Verification command:

```powershell
dotnet build src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal
git diff --check
```

Result: build passed with 0 warnings and 0 errors; `git diff --check` passed. Tests were not run.

## M3.3 pattern candidate commit - 2026-12-25

Kept PatternInsertionDialog's apply-time generation and MainForm's `PatternInsertionPlan` conflict resolution. MainForm now submits the resolved candidate directly through the same document-revision-checked `ReplaceTimelineActionsCommand` used by timeline replacement, so the session editing workflow applies it and records its `ActionEdit`. `Funscript.ReplaceActionsAtomically` rejects identical candidates before history changes; dirty state, undo, and redo therefore remain untouched for a no-op. Stop/Replace/Merge planning and boundary behavior remain in Common and MainForm.

Verification command:

```powershell
dotnet build src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal
git diff --check
```

Result: build passed with 0 warnings and 0 errors; `git diff --check` passed. Tests were not run.

## M3.4 headless edit/history tests - 2026-12-26

Moved edit semantics into `EditorEditingWorkflowTests`, exercising insert/no-op/redo, selection, move/delete, atomic replacement, saved checkpoints, dirty state, and redo invalidation through `EditorSession` without constructing MainForm or TimelineControl. Updated remaining timeline tests to bind a session only where they exercise editing input or drag commit; geometry, pan, zoom, playback follow, and key decoding remain UI-level tests. Drag coverage now asserts that movement changes only the local preview until completion. Removed TimelineControl's standalone `ActionHistory`, undo/redo/commit/replacement methods, and unused `ScriptChanged` event.

Verification command:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~EditorEditingWorkflowTests|FullyQualifiedName~NumericPositionEntryTests|FullyQualifiedName~TimelineNavigationTests|FullyQualifiedName~UserFilePreservationTests" --verbosity minimal
git diff --check
```

Result: 35 targeted tests passed, 0 failed or skipped. The first run exposed an incorrect dirty-state expectation in the new replacement test; the test was corrected to checkpoint before replacing, then the same targeted suite passed. The initial build also identified the now-removed unused `ScriptChanged` event.

## M3.5 editing and pattern boundary verification - 2026-12-26

Verified ordered session edits, replacement at an existing timestamp without duplicate points, selection after edits and undo, no-op preservation of dirty/redo state, and redo invalidation after branching. Added `CompletedActionDragCommitsAsOneUndoableMove`: the model remains unchanged during preview and one undo restores the action before the completed drag. Existing Common tests cover pattern conflict discovery, timestamp collisions, Stop/Replace/Merge results, boundary preservation, KeepExisting no-op behavior, and invalid candidates.

Verification commands:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~EditorEditingWorkflowTests|FullyQualifiedName~NumericPositionEntryTests" --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~FunscriptTests|FullyQualifiedName~ActionHistoryTests|FullyQualifiedName~PatternInsertionPlanTests" --verbosity minimal
git diff --check
```

Result: 22 editor tests and 49 Common tests passed, 0 failed or skipped; `git diff --check` passed.

## M4.1 document workflow - 2026-12-26

Added `EditorDocumentWorkflow` with explicit New/Open/Save paths and discard answers plus completed/cancelled/failed results. MainForm continues to collect chooser paths and prompt answers; the session workflow enforces dirty replacement admission, loads candidates before replacing the current document, and updates path plus saved checkpoint only after persistence succeeds. Save As uses the same Save operation with the chooser's explicit path. New/Open replacement and Save path changes publish session state; TimelineControl now reads the immutable published action snapshot rather than retaining a mutable Funscript reference. Recorded the M4 decisions in DESIGN.md: preserve prompt/cancel/failure behavior, keep dialogs in MainForm, keep dirty state as data, retain immediate pattern preference writes, and retain best-effort close-time EditorSettings persistence.

Verification commands:

```powershell
dotnet build src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~EditorDocumentWorkflowTests|FullyQualifiedName~UserFilePreservationTests|FullyQualifiedName~EditorEditingWorkflowTests|FullyQualifiedName~NumericPositionEntryTests|FullyQualifiedName~TimelineNavigationTests|FullyQualifiedName~EditorSessionViewRegistrationTests" --verbosity minimal
git diff --check
```

Result: build passed with 0 warnings and 0 errors; 39 targeted editor tests passed, 0 failed or skipped; `git diff --check` passed. Tests cover KeepEditing admission before load, failed-open preservation, successful open/new reset, and failed/successful save path and checkpoint behavior. A full editor-suite run completed with 593 passed and 4 failed: three playback tests still target the removed `MainForm._mpv` field, and `EditorSessionViewRegistrationTests` failed only in the full run while passing in the targeted run (its injected synchronization context is bypassed when the test runner supplies a current context). These are outside M4.1; playback migration is scheduled for M5.

## M4.3 document compatibility and persistence - 2026-12-26

Kept Common Funscript serialization and staged atomic-save behavior unchanged. Added an end-to-end session workflow test that opens, saves, and reloads an empty document with unknown root metadata intact. Existing Common tests cover empty document variants, lowercase action fields and reload compatibility, unknown root properties, invalid replacement atomicity, and failed staged writes preserving the destination and removing temporary files. The document workflow test verifies that a failed save does not update the selected path or clear dirty state. Reviewed settings paths: pattern insertion/conflict choices still call `EditorSettings.Save` immediately, and MainForm still saves EditorSettings best-effort only after accepted close; no settings timing change was introduced.

Verification commands:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~EditorDocumentWorkflowTests|FullyQualifiedName~UserFilePreservationTests" --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~FunscriptTests" --verbosity minimal
git diff --check
```

Result: 4 editor workflow/preservation tests and 15 Common Funscript tests passed, 0 failed or skipped; `git diff --check` passed.

## M4.4 form document authority removal - 2026-12-26

Removed MainForm's direct reads of the session's mutable document, path, dirty flag, and history booleans. MainForm now reads the published state for display and chooser defaults, asks the document workflow whether replacement or close requires discard confirmation, and passes the prompt answer back. The workflow revalidates admission before transition. The staged close flow keeps the session alive when the user cancels; a new headless test verifies further edits remain possible. Pattern planning now uses one published document snapshot and submits its revision, so a candidate planned against an older document is rejected. Removed the direct session `MarkSaved` helper and duplicate title update method; UI file handlers are named as request/chooser adapters, and all saved checkpoints flow through `SaveDocument`.

Verification command:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~EditorDocumentWorkflowTests|FullyQualifiedName~UserFilePreservationTests|FullyQualifiedName~EditorEditingWorkflowTests|FullyQualifiedName~NumericPositionEntryTests|FullyQualifiedName~TimelineNavigationTests" --verbosity minimal
git diff --check
```

Result: 40 targeted editor tests passed, 0 failed or skipped; `git diff --check` passed. Source scan confirms MainForm no longer references session `Document`, `DocumentPath`, `IsDirty`, `CanUndo`, `CanRedo`, `MarkSaved`, or `ReplaceDocument` members.

## M4.5 document save revision and retry verification - 2026-12-26

Save now captures the session document revision before persistence. After a successful write, the workflow updates path and saved checkpoint only if that exact revision is still current; otherwise it returns `Stale`, preserves dirty/path state, and MainForm asks the user to save again. Passing a null Save path represents chooser cancellation and has no state effect. Tests cover KeepEditing cancellation, failed Open preservation, canceled Save, failed Save followed by retry, and a save callback that commits a newer edit before returning; the old write does not mark the newer revision saved, and retrying with the current revision succeeds.

Verification command:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~EditorDocumentWorkflowTests|FullyQualifiedName~UserFilePreservationTests|FullyQualifiedName~EditorEditingWorkflowTests" --verbosity minimal
git diff --check
```

Result: 9 targeted editor tests passed, 0 failed or skipped; `git diff --check` passed. The initial full-suite run found four stale test failures; these were fixed and the final full-suite result is recorded below.

## Full editor suite after test-seam migration - 2026-12-26

Changed view registration to prefer the injected synchronization-context factory, which makes the queued-context test deterministic even when the test runner has its own current context. Migrated the three playback tests from the removed MainForm `_mpv` field to the session-owned `EditorSession.Playback` seam.

Verification commands:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~EditorSessionViewRegistrationTests|FullyQualifiedName~MpvSessionReplacementTests|FullyQualifiedName~SpeedObservation_RoundsStoredValueBeforeSpinnerStep" --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal
git diff --check
```

Result: the formerly failing focused tests passed (7 total); the full editor suite passed all 600 tests, with 0 failed or skipped; `git diff --check` passed.

## M5.1 playback workflow extraction - 2026-12-26

Added `EditorPlaybackWorkflow` as the playback owner coordinated by `EditorSession`. It serializes launch/attach transitions, tracks playback generations, owns cancellation, attaches/detaches `MpvSession`, and terminates only a process started by the editor. Process launch/liveness/termination use an injectable `IPlaybackProcessHost`. Session playback commands now route through the workflow. Relative/absolute seeks, paused seek confirmation and retry, speed writes, and keyboard speed queuing are workflow responsibilities. MainForm retains UI command translation and playback/timeline rendering.

Verification commands:

```powershell
dotnet build src/ScriptSyncPilot.FunscriptEditor/ScriptSyncPilot.FunscriptEditor.csproj --no-restore -m:1 --verbosity minimal
dotnet build src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal
git diff --check
```

Result: editor and editor test projects compiled with 0 warnings and 0 errors; `git diff --check` passed. Migrated seek ownership tests to exercise the workflow boundary. Tests were not executed here; playback workflow verification continued through M5.5, and a real mpv integration trial remains for M7.

## M5.2 playback commands and published observations - 2026-12-26

MainForm now sends generation-checked commands for launch, attach/detach, stop, play/pause, absolute/relative/frame seek, speed, direction, and queued keyboard speed. Keyboard shortcut and keypad mapping stays in the views. EditorSession publishes connection, pause, position, duration, frame rate, speed, endpoint, pending speed, and transition state. TimelineControl renders playhead/duration/frame rate from the snapshot; MainForm renders transport controls and playback readouts from the same snapshot. Mpv observations are captured by the playback workflow and session-delivered on the registered view context; obsolete form-side Mpv rendering callbacks were removed.

Verification command:

```powershell
dotnet build src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal
git diff --check
```

Result: editor, HandySync dependency, and editor test projects compiled with 0 warnings and 0 errors; `git diff --check` passed. Tests were not executed. Full behavioral tests continued through M5.5; manual mpv checks remain for M7.

## M5.3 playback ownership and observation verification - 2026-12-27

Added named-pipe playback tests that exercise the workflow with a controlled mpv IPC peer and injected process host. Coverage pins launch arguments (`--pause`, `--speed=1`, IPC pipe and video path), detach and matching-pipe reattach of an owned process, owned shutdown and replacement cleanup, external-player detach/shutdown preservation, pause/position/duration/frame-rate/speed observations, stale callbacks after replacement, and direction-before-keyboard-speed command order. Shutdown is also checked for idempotent process termination.

Verification command:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~EditorPlaybackWorkflowTests" --verbosity minimal
git diff --check
```

Result: all 5 focused playback workflow tests passed, 0 failed or skipped. These tests establish workflow behavior against a controlled IPC peer; no real mpv process or external player was exercised. The GUI/mpv integration trial remains outstanding for M7.

## M5.4 form playback path removal - 2026-12-28

Removed MainForm's cached observed-speed field and the superseded form-owned speed error/stale-update helpers. Speed stepping now reads the published playback observation or current speed input, while the reset control updates its input before dispatching the explicit speed command. MainForm's disconnect callback now only logs; `EditorPlaybackWorkflow` invalidates and cleans up the disconnected session and any owned process itself.

Removed `EditorSession`'s mutable playback setter, compatibility adoption method, direct playback factory, and unused current-session/shutdown accessors. Playback observations remain available through immutable state; workflow-specific tests use the workflow boundary. Migrated form/session playback tests to attach through controlled named-pipe peers and removed tests that only exercised superseded MainForm helpers. Added a reusable `MpvTestPipe` test peer.

Verification command:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~MpvSessionReplacementTests|FullyQualifiedName~PlaybackSpeedCommandTests|FullyQualifiedName~EditorPlaybackWorkflowTests" --verbosity minimal
git diff --check
```

Result: all 18 focused playback workflow, speed, and stale-session tests passed, 0 failed or skipped; `git diff --check` passed. Full editor-suite and real-player integration checks remain for M7.

## M5.5 playback lifecycle and follow verification - 2026-12-28

Added controlled IPC cases for replacing a player while paused-seek confirmation is waiting on a position query, disconnecting an editor-owned player during that query, and reporting failures from the current session's seek and toggle commands. These assert stale errors do not leak after replacement/disconnect and owned-process cleanup still occurs. Existing tests cover external-player preservation and ownership transfer rules. Added a UI integration test that delivers playing position observations through EditorSession to TimelineControl and verifies follow advances the viewport while preserving zoom.

Verification command:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~EditorPlaybackWorkflowTests|FullyQualifiedName~MpvSessionReplacementTests|FullyQualifiedName~PlaybackSpeedCommandTests|FullyQualifiedName~NumericPositionEntryTests" --verbosity minimal
git diff --check
```

Result: all 41 focused playback lifecycle, speed, replacement, and timeline tests passed, 0 failed or skipped. The IPC peer is controlled and in-process; no real mpv or external-player GUI trial was run. That remains an M7 manual integration check.

## M6.3 view-to-workflow command boundary - 2026-12-28

Removed the generic `EditorSession.CommandRequested` event and its MainForm handler. `EditorSession.Dispatch` now handles document/edit/history/playback commands directly and returns false for unowned commands. Keypad input goes from the control as an explicit `KeypadInputCommand` to `EditorPlaybackWorkflow`, which owns keypad direction/mode, maps keypad speeds, and applies keyboard speed steps from published player observations and workflow-owned limits. Those keypad observations are published in session playback state for display. Point-navigation buttons and timeline shortcuts call view-local timeline navigation directly; the resulting seek remains an explicit playback command.

MainForm still reads control values at the UI edge to form explicit speed, video-path, and pipe commands and to persist UI settings. Rendering writes control `Enabled`, `Text`, and `Value` from immutable session state. No document/edit/history/playback owner reads those control values, and no core command is routed through a form callback.

Verification commands:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal
git diff --check
```

Result: all 606 editor tests passed, 0 failed or skipped; `git diff --check` passed. A focused IPC test confirms keypad mode/direction/speed commands execute through the playback workflow, and session-dispatch coverage confirms unowned commands are rejected. Real-player GUI checks remain for M7.

## M6.4 dead bridge and duplicate state cleanup - 2026-12-28

Removed TimelineControl's direct `LoadScript` mutation path, private action-list copy, selected-index test accessor, and separate document-revision callback. Timeline edits now dispatch through the bound EditorSession and refresh from its published immutable state after each synchronous command, so a completed multi-command gesture uses the latest revision and selection. Session accessors that duplicated published document/path/history/playback data and workflow accessors that leaked the adapter or duplicated generation state were removed. Playback lifecycle tests now attach/detach through session commands, while timeline tests seed standalone views with immutable `EditorSessionState` snapshots. No production callers remain for the removed compatibility paths.

The current event notifications were checked before cleanup. MainForm consumes playback attach/disconnect/failure notifications for user-visible logs. Timeline notifications report seek intent and view-local zoom, navigation, readout and keypad input; these events retain production subscribers. Pattern insertion planning in MainForm remains the previously documented M3.3 workflow-coordination seam.

Verification commands:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~DeleteDuringActionDrag|FullyQualifiedName~Insertion_ValidatesRange|FullyQualifiedName~Editor_DropsQueuedNotificationsAfterSessionReplacement" --verbosity minimal
git diff --check
```

Result: the combined run passed the drag and insertion tests; the stale-playback-notification test initially timed out because the test synchronously blocked UI delivery while writing IPC observations. After updating that test to pump the UI during controlled writes, its focused rerun passed. All 3 targeted tests therefore passed across those runs; `git diff --check` passed. The complete editor and solution suites are deferred to M7.

## M6.5 permanent architecture update - 2026-12-29

Updated [the permanent FunscriptEditor architecture](../../FunscriptEditor/ARCHITECTURE.md) to match the implemented owners. It now describes `EditorApplication`/`EditorSession` composition and immutable state delivery; the editing/history and document workflows; playback workflow and `IEditorPlaybackAdapter`; and the responsibilities that remain in MainForm and TimelineControl. Added C4 system-context and application-component diagrams. The document also records the remaining MainForm pattern-planning seam, which resolves a candidate and applies it through a revision-checked session command. Prior descriptions that assigned document/history and mpv lifecycle ownership to the views were revised. Existing feature contracts for timeline geometry, speed readouts, insertion, patterns, persistence, and playback behavior remain documented.

This is a documentation-only milestone. `git diff --check` passed; no tests were run for M6.5.

## M7.1 full build and test verification - 2026-12-29

Environment: Windows x64 (OS build 10.0.26300), .NET SDK 11.0.100, MSBuild 18.12.2, .NET 10 target/runtime. Restore reported all projects up to date.

Commands and results:

```powershell
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
```

Passed: all solution projects built, 0 warnings and 0 errors.

```powershell
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj -m:1 --verbosity minimal
```

Passed: 100 tests, 0 failed, 0 skipped.

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal
```

Passed: 607 tests, 0 failed, 0 skipped. Combined, both complete test projects passed 707 tests.

These are automated build and test results. They do not verify interaction with a real mpv process, an external player, or physical hardware. No GUI/mpv trial was run as part of M7.1; those checks remain listed under M7.2.

## M7.2 manual GUI and player check status - 2026-12-30

The available Windows computer-use helper failed its launch call with `unknown or expired node_repl continuation` on the initial attempt and again when retried on 2026-12-30. Refreshed window inventories showed no FunscriptEditor process or window after either attempt. The built editor executable exists at `src/ScriptSyncPilot.FunscriptEditor/bin/Debug/net10.0-windows/ScriptSyncPilot.FunscriptEditor.exe`, and `mpv.exe` is installed at `F:\VR Flat Player\mpv\mpv.exe`. The user then performed the requested GUI/player checks manually and reported the outcomes below; this supersedes the earlier automation-helper blocker for test coverage.

The user reports that File Workflows, Editing and history, Pattern behavior, Keyboard and timeline, Playback and ownership, and the current-point ring all passed. The user also retested New during an active drag: a clean document opens without prompting; on a dirty document, choosing **No** keeps the current document and reverts the drag. The current-point ring fallback for unavailable player frame rate has both the `PointOnExactPlayheadTimestampGetsRingWhenFrameRateIsUnavailable` regression and user visual confirmation. See [manual-verification.md](manual-verification.md). The drag cancellation behavior is fixed in code on mouse-capture loss, and the new `LosingMouseCaptureDuringActionDragCancelsPreviewAndPreventsCommit` regression passes. M7.2's targeted software/player checks are complete based on the user's report. Physical-device testing is not applicable because FunscriptEditor does not send commands to hardware; the mpv version and detailed step-by-step observations were not recorded.

## Manual GUI and mpv trial

User-reported outcomes for file/edit/history/pattern workflows, timeline input, playback transport, external-player ownership, and shutdown are listed in [manual-verification.md](manual-verification.md). Physical-device testing is outside FunscriptEditor's scope because it does not control hardware. Detailed OS/mpv version and step-by-step notes were not supplied.

## Limitations and follow-up

None assessed yet. Add only observed limitations and link follow-up issues; do not mark unresolved acceptance requirements complete by inference.
