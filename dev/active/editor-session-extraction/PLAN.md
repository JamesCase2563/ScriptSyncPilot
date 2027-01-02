# FunscriptEditor session extraction

Status: M1-M7 implementation and verification complete; M8 concurrency redesign planned; M9 PR and archive closeout pending. Updated: 2027-01-02.

Issue: [#87](https://github.com/JamesCase2563/ScriptSyncPilot/issues/87). Parent: [FunscriptEditor GUI improvements #58](https://github.com/JamesCase2563/ScriptSyncPilot/issues/58).

Branch: `issue/87-editor-session-extraction`.

Affected projects: ScriptSyncPilot.FunscriptEditor and ScriptSyncPilot.FunscriptEditor.Tests. Common is reused as-is unless M1 identifies a narrowly scoped shared defect; no editor-specific service or controller belongs in Common.

Design: [DESIGN.md](DESIGN.md). Verification and baseline: [VERIFICATION.md](VERIFICATION.md). Follow the [development conventions](../../README.md) and current [FunscriptEditor architecture](../../FunscriptEditor/ARCHITECTURE.md).

## Scope

Extract editor document/edit/history, persistence decisions, and mpv playback coordination from `MainForm` and `TimelineControl` into one shared session with focused workflows. Forms and controls gather input and render published state. Reuse `Funscript`, `ActionHistory`, `PatternGenerator`, `PatternInsertionPlan`, and `MpvSession`.

Preserve current user-visible and file behavior, action ordering, selection, no-op/history/redo semantics, pattern conflict policy, unsaved-change prompts, failed-save state, keyboard/timeline behavior, playback command ordering, stale-session rejection, cancellation, and owned-versus-external mpv cleanup. New features, multi-track/project formats, GUI redesign, duplicate model/history, and a catch-all Common service are excluded.

## Milestones and tasks

Each implementation milestone must route the production path through the extracted boundary, migrate relevant tests, and remove superseded form/control paths once callers move.

### M1 - Audit, baseline, and behavior characterization

- [x] Read issue #87, development conventions, editor architecture, and relevant Common model/history/pattern/mpv contracts. The issue and canonical sources are reflected in [DESIGN.md](DESIGN.md); see the ownership and contract summary there.
- [x] Inventory MainForm, TimelineControl, dialogs, settings, Common helpers, all production callers, and tests that depend on form/control internals; record findings in [INVENTORY.md](INVENTORY.md).
- [x] Trace current document, history, selection, persistence, pattern, launch/attach/transport, and shutdown ownership and write the current-to-target boundaries in [DESIGN.md](DESIGN.md#current-to-target-boundary-trace-m13).
- [x] Establish clean baseline build and complete application/Common test counts in [VERIFICATION.md](VERIFICATION.md#m14-clean-debug-baseline---2026-12-22): Debug solution build passed with 0 warnings/errors; 591 application and 100 Common tests passed, 0 failed/skipped.
- [x] Characterize action insert/move/delete/group/pattern behavior, selection and no-op/redo rules, New/Open/Save/Save As/cancel/failure, and owned/external playback lifecycle before migration. Current contracts, executed tests and gaps are recorded in [VERIFICATION.md](VERIFICATION.md#m15-behavior-characterization---2026-12-22).
- [x] Record open decisions and any behavior discrepancies before choosing implementation contracts in [DESIGN.md](DESIGN.md#open-decisions-and-behavior-discrepancies-m16); verification gaps are also tracked there.

### M2 - Session composition and published state

- [x] Add one editor session/composition path that creates one document/history/playback state owner with injectable dependencies for headless tests. `EditorApplication` creates one `EditorSession`; the production startup passes that session into `MainForm`, which shares its document/history with `TimelineControl` and creates playback through the session. See [M2.1 verification](VERIFICATION.md#m21-session-composition---2026-12-23).
- [x] Define immutable/versioned document, selection/history, dirty, playback and command-availability state; ensure views render state and cannot publish application facts. Session snapshots copy action data into read-only collections and views reject older revisions. See [M2.2 verification](VERIFICATION.md#m22-versioned-published-state---2026-12-23).
- [x] Register MainForm and TimelineControl to the same session and route input as explicit commands; preserve UI-thread delivery and reject stale snapshots/results. State deliveries use each registered view's captured synchronization context and skip disposed/hidden views or obsolete revisions; playback commands carry and validate playback generations. See [M2.3 verification](VERIFICATION.md#m23-view-registration-and-command-delivery---2026-12-23).
- [x] Keep pixel geometry, hit testing, zoom/pan/follow, hover and drag preview in TimelineControl. Published document data remains semantic; the timeline computes coordinates and paints its transient drag preview locally until the completed gesture publishes. See [M2.4 verification](VERIFICATION.md#m24-timeline-presentation-boundary---2026-12-25).
- [x] Verify multiple/hidden views do not create duplicate documents, histories, mpv sessions, timers or handlers. A headless registration test confirms one session/document/history, lazy playback, shared snapshot delivery, hidden/disposed callback suppression, and single command dispatch; source scan found no editor timers. See [M2.5 verification](VERIFICATION.md#m25-multiple-and-hidden-view-check---2026-12-25).

### M3 - Editing, selection, and history

M3 behavior choices are recorded in [DESIGN.md](DESIGN.md#m3-decisions-2026-12-25).

- [x] Move logical selection and insert/move/delete/replace commands behind the session/editing workflow, reusing Common Funscript and ActionHistory. `EditorEditingWorkflow` owns selection and applies version-checked session commands; production timeline gestures submit semantic edits, with local drag preview and legacy standalone-control support retained for unmigrated tests. See [M3.1 verification](VERIFICATION.md#m31-session-editing-commands---2026-12-25).
- [x] Move undo/redo and dirty/saved checkpoint authority out of TimelineControl/MainForm; keep gestures in the timeline and commit completed gestures once. Undo/redo and save checkpoints now execute through the session; completed drags submit one session move after local preview. See [M3.2 verification](VERIFICATION.md#m32-session-history-authority---2026-12-25).
- [x] Route pattern candidate application through the same edit/history command while retaining PatternGenerator/PatternInsertionPlan behavior and no-op semantics. MainForm still generates/plans/resolves conflicts, then submits the resolved candidate as the session's version-checked replace command; no-op candidates do not alter history or dirty state. See [M3.3 verification](VERIFICATION.md#m33-pattern-candidate-commit---2026-12-25).
- [x] Migrate edit/history tests to run without MainForm/TimelineControl where practical; remove superseded mutation/history entry points. Edit/history contracts are covered through `EditorSession` without WinForms; timeline tests retain only UI input and gesture coverage. See [M3.4 verification](VERIFICATION.md#m34-headless-edit-history-tests---2026-12-26).
- [x] Verify timestamp ordering, selection retention, duplicate timestamp replacement, no-op, redo invalidation, drag grouping, and pattern conflict boundaries. Headless session tests verify ordered replacement, selection, no-op and redo behavior; one completed timeline drag undoes as one move; Common pattern planning tests cover conflict and boundary policies. See [M3.5 verification](VERIFICATION.md#m35-editing-and-pattern-boundary-verification---2026-12-26).

### M4 - Document workflows and persistence

- [x] Move New/Open/Save/Save As admission and state transitions into a focused document workflow using explicit paths and prompt answers. `EditorDocumentWorkflow` handles New/Open prompt cancellation and load/save failures; Save As is Save with the selected path, and chooser cancellation leaves state untouched. See [M4.1 verification](VERIFICATION.md#m41-document-workflow---2026-12-26).
- [x] Keep dialogs and unsaved-change prompts in MainForm; session owns whether a transition proceeds and the resulting document/path/history state. The workflow rechecks discard answers and commits path/checkpoint only after successful save.
- [x] Preserve empty documents, unknown JSON properties, file compatibility, atomic save, failed-save dirty/path preservation, and settings behavior. Common file-format and staged-save tests pass; document workflow tests verify empty/unknown-property round trips and failed-save state preservation. Existing immediate pattern preference writes and best-effort accepted-close settings persistence remain in place. See [M4.3 verification](VERIFICATION.md#m43-document-compatibility-and-persistence---2026-12-26).
- [x] Remove form-owned script/path/dirty decisions and superseded load/save helpers after migration. MainForm consumes published document/history facts, asks the session for replacement/close admission, and passes prompt answers; old direct document/path access and checkpoint/load/title helpers are gone. See [M4.4 verification](VERIFICATION.md#m44-form-document-authority-removal---2026-12-26).
- [x] Verify cancel/failure/retry behavior and that saving marks only the successfully persisted current document revision. Save captures the document revision before persistence and refuses to mark a later revision saved; canceled and failed Save/Save As leave path/checkpoint unchanged. See [M4.5 verification](VERIFICATION.md#m45-document-save-revision-and-retry-verification---2026-12-26).

### M5 - Playback workflow

- [x] Move mpv launch/attach/detach, identity/cancellation, transport/seek/speed workflows, delayed seek confirmation, and owned-process cleanup behind a focused playback workflow coordinated by the session. `EditorSession` coordinates an `EditorPlaybackWorkflow` with an injectable process host; playback commands, seek generations/confirmation, keyboard speed ordering and owned-process lifecycle are outside MainForm. Views retain command input and presentation.
- [x] Keep transport controls, keyboard translation, readouts and timeline presentation in views; pass explicit commands and render published observations. MainForm translates controls/keys into generation-checked commands; MainForm and TimelineControl render immutable playback snapshots, and the workflow posts observation changes through the session's view context.
- [x] Preserve external-player ownership, launch defaults, pause/position/duration/frame-rate/speed observation, stale callback rejection, keyboard-speed ordering, and shutdown behavior. Headless IPC tests cover launch arguments, owned/external attach-detach-shutdown, current observations, stale callbacks, and direction/speed command order. See [M5.3 verification](VERIFICATION.md#m53-playback-ownership-and-observation-verification---2026-12-27); real mpv checks remain for M7.
- [x] Remove form-owned mpv fields/workflow implementations and compatibility paths after all callers/tests migrate. MainForm no longer caches player speed or implements transport error/stale-update helpers; EditorSession no longer exposes player adoption/setter or direct creation helpers; tests attach through the playback workflow with a controlled IPC peer. Disconnect cleanup now belongs to the playback workflow. See [M5.4 verification](VERIFICATION.md#m54-form-playback-path-removal---2026-12-28).
- [x] Verify replacement/disconnect during awaits, transport error handling, owned/external cleanup, and timeline follow behavior. Controlled IPC tests cover late paused-seek queries, disconnect cleanup, current transport errors, stale suppression, player ownership, and published playing positions following the timeline without changing zoom. See [M5.5 verification](VERIFICATION.md#m55-playback-lifecycle-and-follow-verification---2026-12-28); real-player interaction remains for M7.

### M6 - Integrate and remove superseded paths

- [x] Add a small player adapter boundary beneath the playback workflow so session-facing ownership and observations do not depend directly on `MpvSession`. `EditorPlaybackWorkflow` and `EditorSession` now own and observe `IEditorPlaybackAdapter`; `MpvPlaybackAdapter` forwards the existing `MpvSession` operations and events. Existing mpv lifecycle and IPC tests pass (605 editor tests); no alternate player or UI was added.
- [x] Audit every remaining MainForm/TimelineControl responsibility against DESIGN.md and document justified presentation responsibilities. The M6.2 audit records view-local shell/input/rendering/geometry responsibilities and flags the remaining command, pattern-planning, and direct-load seams for M6.3. See [MainForm and TimelineControl responsibility audit](DESIGN.md#mainform-and-timelinecontrol-responsibility-audit-m62-2026-12-28).
- [x] Confirm no core document/edit/history/playback operation reads control Enabled/text/value state or routes through a form workflow callback. Removed the generic session-to-form command callback; keypad input now goes to the playback workflow, timeline navigation stays in the view, and keyboard speed mapping uses workflow-owned settings and observations. Session dispatch rejects unowned commands. UI input handlers still pass explicit user-entered values into commands. See [M6.2 responsibility audit](DESIGN.md#mainform-and-timelinecontrol-responsibility-audit-m62-2026-12-28) for the current boundary notes.
- [x] Remove dead event bridges, aliases, duplicate state and test-only compatibility shims after the final caller migrates. Removed TimelineControl's direct document-loading and selection/revision compatibility accessors, routed edits through its bound session, and removed session/workflow aliases that duplicated published document and playback state. Migrated affected view and playback tests to immutable snapshots and explicit session commands. See [M6.4 cleanup verification](VERIFICATION.md#m64-dead-bridge-and-duplicate-state-cleanup---2026-12-28).
- [x] Update permanent FunscriptEditor architecture to describe implemented owners and remaining view responsibilities. `dev/FunscriptEditor/ARCHITECTURE.md` now documents EditorApplication/EditorSession composition, document/editing/playback ownership, the player adapter boundary, state delivery, and the remaining MainForm pattern-planning and TimelineControl presentation responsibilities. It includes C4 context and component diagrams. Older ownership descriptions for editing, history, pattern application, and playback were updated to match the implementation. See [M6.5 architecture update](VERIFICATION.md#m65-permanent-architecture-update---2026-12-29).

### M7 - Full verification

- [x] Run full solution build and both complete test projects; record commands, results, environment and limitations in VERIFICATION.md. The solution build passed with 0 warnings/errors; Common passed 100/100 and FunscriptEditor passed 607/607 on Windows with .NET SDK 11.0.100. No real-player GUI trial was part of this automated milestone. See [M7.1 full automated verification](VERIFICATION.md#m71-full-build-and-test-verification---2026-12-29).
- [x] Perform targeted GUI/mpv checks for file workflows, editing/history, pattern behavior, keyboard/timeline interactions, playback transport, external player ownership and shutdown; record unavailable hardware/player checks honestly. The user reports all requested software/player checks and the current-point ring retest passed. The ring fallback also has an automated regression. Physical-device testing is not applicable because FunscriptEditor does not command hardware. See [manual-verification.md](manual-verification.md) and [M7.2 manual GUI/player check status](VERIFICATION.md#m72-manual-gui-and-player-check-status---2026-12-30).

### M8 - Serialize playback concurrency

Use the [concurrency improvement suggestion](concurrency-suggestion-001.md) as the design basis. Keep this milestone focused on playback state ownership, transport ordering, and deterministic race verification; retain the existing editor session and view boundaries.

- [ ] Define and inject a serialized, non-reentrant playback dispatcher. State mutations, adapter observations, and operation completions must enter the dispatcher; it must never block on player I/O. Provide a test dispatcher with the same ordering contract.
- [ ] Define the nonblocking exchange between the playback dispatcher and the session/UI owner: immutable commands and snapshots cross through ordered messages with operation identities; neither side synchronously invokes or waits on the other. Specify how snapshot delivery, stale-message rejection, and reentrancy are handled.
- [ ] Move playback workflow state and copied adapter observations onto the dispatcher. Build published playback state and command availability from one owner-held snapshot; do not read live adapter properties from the UI thread.
- [ ] Define adapter FIFO write admission, coalescing, and cancellation semantics. Writes must reach the player in admission order; superseded work may be coalesced only before it is written. Shutdown must cancel queued work and retire in-flight work for the old player generation.
- [ ] Scope operation identities by player generation and operation type, so seek, speed, and other completions do not invalidate unrelated work. Define how unsolicited player observations reconcile with pending operations.
- [ ] Keep attach, process ownership, replacement, detach, and shutdown in a lifecycle coordinator separate from ordinary adapter writes. Preserve owned-process cleanup, external-player survival on detach, and valid failed-attach diagnostics after cleanup.
- [ ] Keep timeline gestures tied to the document revision that produced them and cancel them before selection/delete commands after replacement. Preserve TimelineControl geometry, hit testing, zoom/pan, follow, hover, and drag preview responsibilities.
- [ ] Add deterministic tests controlling admission, player write, response, and completion processing without timing sleeps. Cover newer/reentrant and relative seeks, frame-step ordering, independent operation completion, replacement during writes, stale errors, failed attach, coalescing, unsolicited observations, ownership, and shutdown. Assert response processing, not only pipe writes.
- [ ] Add and run a deterministic timeline replacement/Delete regression test: begin a point drag, replace the document before the view receives its update, then press Delete; verify the stale gesture is canceled and no action in the replacement document is removed.
- [ ] Update `dev/FunscriptEditor/ARCHITECTURE.md` for the implemented dispatcher and message boundaries. Repeat the relevant manual GUI/mpv checks after the redesign, then run the full solution build and both test projects. Record commands, results, environment, and limits in VERIFICATION.md; M7's pre-redesign verification does not satisfy this task.

#### M8 completion criteria

- [ ] Playback and session/UI dispatchers exchange immutable, ordered messages without synchronous cross-dispatcher calls or waits; neither dispatcher blocks on player I/O.
- [ ] Deterministic tests without timing sleeps verify playback ordering and the timeline replacement/Delete regression, including that responses are processed and stale actions do not affect replacement state.
- [ ] Permanent architecture documentation and relevant manual GUI/mpv checks reflect and verify the redesigned implementation; M7's earlier evidence is retained as historical verification only.
- [ ] Full solution build and both test projects pass, with M8 evidence recorded in VERIFICATION.md.

### M9 - PR and archive closeout

- [ ] Record PR #102 outcome and remaining follow-up issues in this plan.
- [ ] Archive the complete work folder under `dev/archive/YYYY-MM-editor-session-extraction/` and update links following dev/README.md.

## Verification commands

Run focused tests for each changed boundary. Final solution checks from repository root:

```powershell
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal
git diff --check
```

Record automated evidence separately from manual GUI/mpv trials. Passing mocks must not be described as proof of external-player ownership or real playback behavior.
