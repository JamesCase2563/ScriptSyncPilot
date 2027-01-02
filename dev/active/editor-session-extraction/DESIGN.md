# FunscriptEditor session extraction design

Issue: [#87](https://github.com/JamesCase2563/ScriptSyncPilot/issues/87), under [FunscriptEditor GUI improvements #58](https://github.com/JamesCase2563/ScriptSyncPilot/issues/58).

Implementation sequence lives in [PLAN.md](PLAN.md); verification evidence lives in [VERIFICATION.md](VERIFICATION.md). Follow the [development conventions](../../README.md#ui-and-application-logic-boundaries) and preserve the existing [FunscriptEditor architecture contracts](../../FunscriptEditor/ARCHITECTURE.md).

The M1.2 production caller, Common contract, and test dependency map is recorded in [INVENTORY.md](INVENTORY.md).

## Goal and scope

Move editor application state and workflows out of `MainForm` and `TimelineControl` into one reusable editor session with focused collaborators. The form and timeline remain views: they translate UI input into commands and render published state. Reuse Common's `Funscript`, `ActionHistory`, `PatternGenerator`, and `PatternInsertionPlan`; do not introduce a competing document/history model.

Preserve existing editing, selection, undo/redo, dirty/save, file compatibility, pattern insertion, mpv transport, keyboard, timeline navigation and visual behavior. This is an ownership refactor, not a feature or GUI redesign. No new project or Common controller layer is planned.

## Current ownership to separate

`MainForm` currently owns the live `Funscript`, file path, dirty checks through timeline history, dialogs, save/open/new decisions, pattern application, mpv session/process identity, playback operations, asynchronous seek/speed generations, and shutdown. `TimelineControl` owns drawing and pixel-space interaction, but also mutates the script, owns `ActionHistory`, and performs logical insert/move/delete/undo/redo operations. The form reads history and document fields directly and updates controls from events rather than one published session projection.

The current model and history are valuable implementation boundaries. `ActionHistory` stores reversible deltas and a saved checkpoint; edits should continue to produce the same history/no-op/redo-invalidation semantics. `PatternInsertionPlan` remains the pure conflict-resolution planner. `MpvSession` remains the Common transport primitive; the editor session/playback workflow owns its identity, command ordering and lifecycle.

## Target ownership

| Component | Responsibility |
| --- | --- |
| `FunscriptEditorSession` (name provisional) | One document and path, logical selection, `ActionHistory`, dirty/saved state, edit commands, command admission, published immutable view state, and coordination of document and playback workflows. |
| Focused editing workflow/service | Logical insert, move, delete, replace/pattern-apply, undo/redo and selection updates using the existing `Funscript` and `ActionHistory`. It has no WinForms or pixel geometry dependency. |
| Focused document workflow/service | New/open/save/save-as decisions and state transitions from explicit paths and prompt answers. It preserves serialization and atomic-save behavior and updates document path/history checkpoint only on successful operations. |
| Focused playback workflow | Owned/external mpv launch rules, attach/detach, current-session identity, transport commands, delayed seek confirmation, speed ordering, cancellation and cleanup. It shares session state/dispatcher and does not own a second document or history. |
| `MainForm` | Menus, file dialogs, unsaved-change prompts, transport/input translation, status/error presentation, settings UI/persistence inputs, and rendering session snapshots. It does not decide document workflow outcomes or own mpv lifecycle. |
| `TimelineControl` | Drawing, hit testing, pixel/time conversion, viewport zoom/pan/follow, drag previews and selection/playhead presentation. Completed user gestures emit semantic commands/data; the control does not mutate the authoritative script or history. |
| Pattern dialog and other dialogs | Gather parameters and show previews/results. Candidate generation/planning and final pattern application are coordinated through the session and editing workflow. |
| `EditorSettings` | Existing settings format and persistence. Keep editor-only preferences in this app. The exact settings-save owner is to be settled during M1; forms may gather UI preferences but must not own document dirty state. |
| Common | Existing reusable model, history, pattern planning/generation, speed calculations, and mpv IPC primitives. No editor-specific session/workflow moves into Common. |

The names and class count are provisional. Split only around cohesive ownership boundaries that remove form dependencies or enable meaningful headless tests; avoid a catch-all service and avoid extracting view-only geometry.

## Current-to-target boundary trace (M1.3)

The current paths below were traced in MainForm, TimelineControl, the pattern dialogs, EditorSettings, and the Common helpers. The target owner receives explicit inputs and reports results/state; it must not query controls or depend on a particular view being present.

| Concern | Current path and state owner | Target boundary and preserved contract |
| --- | --- | --- |
| Document | MainForm owns `_script` and `_scriptPath`; constructor installs an empty Funscript in TimelineControl and then loads an existing saved path if it exists. New/Open and TimelineControl each receive or replace the script reference. | Session/document workflow owns one Funscript, path, document generation and load/new admission. Parse/load a candidate before replacing current state. A missing startup file remains silently skipped; failed/canceled open leaves current document/path/history untouched. Timeline renders published document data. |
| History and dirty state | TimelineControl owns one ActionHistory, records deltas after direct mutation, and exposes history. MainForm reads IsDirty, enables Undo/Redo, and calls MarkSaved after Save. LoadScript resets history; a completed point drag records one delta at mouse-up. | Editing/session owns the same single ActionHistory and saved checkpoint. Every successful semantic edit records one ActionEdit; null/no-op records nothing and does not clear redo. New/Open reset to a clean checkpoint; successful Save marks the exact persisted revision. Failed/canceled saves do not change checkpoint or document path. |
| Selection | TimelineControl owns `_selectedIndex`; mouse hit-testing selects, drag re-sorts and updates the index, deletion clears it, keyboard/value-bar insertion selects the affected point, undo/redo reselect the applied edit, and navigation reads it. | Session owns logical selection and updates it atomically with document edits/history. Timeline reports hit/gesture intent and renders selected logical action. Index remapping after reorder/edit is part of the edit command contract; pixel hit testing remains in the view. The stable logical identity representation is an M1.5 decision after characterization. |
| Persistence/workflow | MainForm owns unsaved prompts and New/Open/Save/Save As. `Funscript.Load`/`Save` are Common persistence operations. Save updates path and marks history only after Save succeeds. Form close prompts, captures path/pipe/speed-color preferences, calls best-effort `EditorSettings.Save`, removes the wheel filter and shuts playback down. | Document workflow owns transition admission and load/save result/state after MainForm supplies a path and discard answer. Keep dialogs/prompts in MainForm. Reuse Common serialization/atomic-save behavior. Application composition/settings persistence owns settings values and save timing; retain EditorSettings format and best-effort failure behavior. Coordinate accepted close with playback shutdown exactly once. |
| Pattern insertion | PatternInsertionDialog owns input controls, calls Common PatternGenerator for preview using callbacks for current actions/playhead, and sends preview to TimelineControl. MainForm builds PatternInsertionPlan, opens PatternConflictDialog for collisions, resolves Stop/Replace/Merge, then calls TimelineControl.ReplaceActions (one history delta). Dialogs directly save their preference fields. | Dialogs gather generation/conflict choices and display returned preview. Session/edit workflow captures the current document revision, invokes PatternGenerator and PatternInsertionPlan, rejects stale dialog results, and commits the chosen candidate through the normal atomic edit/history path. Preserve boundary actions, conflict/merge choices, modeless dialog behavior, no-op cleanliness, and one undo entry. Settings persistence remains app-local. |
| Launch/attach | MainForm reads video and pipe controls. Launch waits on `_playbackTransitionGate`, shuts down the prior session, starts configured mpv with a generated pipe, paused at 1x, then attaches. Attach waits on the same gate, decides whether an existing owned process matches the pipe, cancels/disposes old IPC state, creates MpvSession and subscribes events. | Playback workflow receives video path or pipe explicitly. It owns transition serialization, process/session identity, MpvSession, event subscriptions and cancellation. Preserve launch defaults, external-player attachment, and the matching-owned-process rule during attach; forms only display outcome and observations. |
| Transport/observations | MainForm owns play/pause, absolute/relative/frame seek, direction, speed, keyboard speed coalescing, pending paused-seek verification/retry, position/pause/duration/frame-rate/speed/disconnect callbacks and UI enabled state. Seek and speed operations capture the current MpvSession; pending operations also use a generation. | Playback workflow owns command ordering, current-session generation, verification/retry, stale-result suppression, safe diagnostics and playback observations. Views translate keys/buttons into commands and render snapshots. Timeline owns follow anchor and viewport geometry; session supplies position/follow intent but does not calculate pixel coordinates. Preserve external speed observation and never store speed in the document/history. |
| Shutdown/ownership | FormClosing cancels close if dirty and the user declines. On acceptance it marks closing, saves settings, removes the message filter, then cancels the player lifetime, disposes MpvSession, clears pending seek state and kills only a live editor-owned process when requested. External mpv is detached but not killed. | Session/application close admission receives the prompt decision and explicit UI settings. On acceptance it closes commands, cancels playback work, invalidates queued callbacks, disposes IPC and terminates only an owned process; report completion so the form can finish closing. Cancel leaves session/playback alive. Disposal is idempotent and retained async operations cannot mutate a replacement/closed session. |

The source inventory is in [INVENTORY.md](INVENTORY.md). This trace does not claim M1 behavior characterization or choose every API: selection identity, composition/dispatcher shape, and settings-close adapter details remain M1.5 decisions.

### MainForm and TimelineControl responsibility audit (M6.2, 2026-12-28)

The current view responsibilities were checked against the target ownership above. These responsibilities are justified because they present UI, translate physical input into explicit commands, or retain view-local geometry. This audit records existing boundaries; it does not authorize behavior changes.

| View | Remaining responsibility | Why it belongs in the view | Boundary and follow-up |
| --- | --- | --- | --- |
| MainForm | Build the window, menus, controls, dialogs, focus behavior, and keyboard routing. | These are WinForms shell and interaction concerns. | Values from controls are translated into commands or app preferences; workflow results and published state drive presentation. |
| MainForm | Show file/video choosers and discard prompts; pass chosen paths and answers to `EditorSession`. | The user interaction and prompt wording are UI concerns. | `EditorDocumentWorkflow` owns admission, persistence outcome, path, and dirty checkpoint. |
| MainForm | Render document path/dirty marker, playback readouts, command availability, errors, and logs from session state or workflow results. | Formatting labels, enabling controls, and showing diagnostics are presentation. | `RenderState` consumes immutable state; it must not infer or write document/history/playback facts from control state. |
| MainForm | Translate transport buttons and keys into playback commands; supply the current configured executable, video path, and IPC endpoint. | Button/key meaning and current launch configuration are application UI inputs. | Playback identity, ordering, observations, and cleanup belong to `EditorPlaybackWorkflow`. Player selection remains single-mpv in this scope. |
| MainForm | Collect and persist editor preferences, including video/pipe paths and speed-color settings. | The current settings UI and its persistence timing are application-shell concerns. | It may copy values out of controls on accepted close; settings must not become document dirty state. Immediate pattern-dialog preference writes remain as characterized. |
| MainForm | Open the pattern dialog, display conflict choices, and report the user's selected resolution. | Creating dialogs and collecting user choices are UI responsibilities. | As recorded for M3.3, MainForm currently creates/resolves `PatternInsertionPlan` and dispatches one revision-checked replace command. This is a known workflow-coordination seam, not a presentation-only responsibility; do not expand it as part of M6.2. |
| MainForm | Translate a physical keypad key event into `KeypadInputCommand`; point-navigation buttons call the timeline view directly. | Key parsing belongs at the UI edge, while the timeline owns viewport and playhead placement for navigation. | Keypad mode/speed mapping is handled by `EditorPlaybackWorkflow` and published back as observations. Point navigation stays local to the view and dispatches seek input; neither path uses a generic session-to-form callback. |
| TimelineControl | Paint actions, playback position, pattern preview, hover/readout geometry, selection, focus, and out-of-movie regions. | Rendering depends on pixel coordinates, viewport dimensions, and local visual state. | Action/document/playback values come from published session snapshots or presentation-only preview inputs. |
| TimelineControl | Own zoom, pan, follow anchor, scroll bar, hit testing, time/pixel conversion, and hover. | These values describe one view's geometry and can differ across views. | The session may publish playback position and follow eligibility; it must not own pixel coordinates or viewport state. |
| TimelineControl | Keep drag and value-bar previews local, cancel stale drags, then dispatch insert/move/delete/select/seek intent with the captured document revision. | Pointer coordinates and uncommitted previews are gesture state. | The session owns the committed document, selection, and history; a completed drag dispatches one semantic edit. |
| TimelineControl | Derive point-navigation availability and the target action from its rendered actions, playhead, and selection; position the playhead and request a seek. | This operation is tied to the current view's playhead and viewport placement. | The logical selection remains session-owned and mirrored from snapshots. Navigation must not mutate document/history or playback directly. |
| TimelineControl | Calculate movement readouts and speed-color ranges for display. | These are visual summaries tied to hovered geometry and the view's configured color scale. | They do not change document or playback facts. |

M6.3 removed the generic `EditorSession.CommandRequested` form bridge. `EditorSession.Dispatch` now handles document/edit/history/playback commands itself and rejects unowned commands; keypad commands go directly to `EditorPlaybackWorkflow`, and timeline navigation stays inside the view. Keyboard speed steps and keypad mapping now use workflow-owned constants and playback observations. MainForm still reads user-entered video/pipe paths and speed-input values to construct explicit commands, and reads control values to persist UI preferences; these are UI-edge inputs, not state reads by document/edit/history/playback owners. Rendering may write control `Enabled`, `Text`, and `Value` from published state.

M6.4 removed `TimelineControl.LoadScript` and the remaining test callers now seed views with immutable published snapshots. Timeline edit dispatch is bound to `EditorSession`; the control no longer stores a second action list or exposes selected-index/document-revision aliases. Session-facing document/path/history/playback aliases that duplicated canonical workflow or published state were removed, and playback tests now attach and detach through session commands. The remaining session playback notifications are consumed by MainForm for user-visible connection and error logging, and timeline events report view-local seek, navigation, zoom, and readout changes; these still have production callers. Pattern planning remains in MainForm as explicitly retained by M3.3; moving it requires a separate workflow boundary and must preserve conflict dialogs and the single revision-checked replacement command.

## Open decisions and behavior discrepancies (M1.6)

These are implementation questions, not authorization to change user-visible behavior. Resolve them when the relevant boundary is implemented, using the characterized behavior above and tests that pin the chosen contract.

| Topic | Current evidence or discrepancy | Decision still open |
| --- | --- | --- |
| Selection identity | Selection is a TimelineControl index and edit operations remap it. Undo/redo selects the first inserted action, otherwise clears selection. | **Resolved for M3 (2026-12-25):** keep the existing action-index representation and visible remapping behavior. Moving a point keeps it selected, deleting it clears selection, undo/redo selects the first inserted action when present or clears selection, and document replacement clears selection. No new stable action identity is needed. |
| In-progress drag | Timeline mutates the live Funscript during mouse movement, while history records a single delta at mouse-up. A canceled gesture/no-op should not create history. | **Resolved for M3 (2026-12-25):** keep preview geometry in TimelineControl; canceling a drag restores the pre-drag actions, and a document change during a drag cancels that gesture. A completed drag records one history entry; a no-op records none. |
| Published state shape | Document actions and playback observations change at different rates; copying all actions for each playback update may be wasteful. | Choose immutable document payload/revision and playback projection boundaries, and how views subscribe/dispatch without stale UI updates. |
| Composition and dispatch | Current form directly owns callbacks, UI-thread marshaling and mpv construction. | Choose session factory/injected dependencies and dispatcher interface, including behavior when a view is hidden or disposed. Keep one app session and reject callbacks from replaced playback generations. |
| File command results | Dirty New/Open asks before the Open chooser; canceling the chooser then leaves the document unchanged. Load errors preserve the current document. Save path/checkpoint change only after successful persistence. | **Resolved for M4.1 (2026-12-26):** EditorDocumentWorkflow takes explicit paths and discard answers and returns completed/cancelled/failed results. MainForm still owns chooser/prompt presentation. |
| Settings persistence | EditorSettings save on accepted close is best-effort. PatternInsertionDialog and PatternConflictDialog also save preference changes during interaction. | **Resolved for M4 (2026-12-26):** preserve immediate dialog-preference writes and best-effort EditorSettings persistence after accepted close. |
| Pattern dialog lifetime | Pattern preview is regenerated against current actions; the modeless dialog can remain open while document state changes. Apply regenerates the pattern using the current script before planning and committing. | **Resolved for M3 (2026-12-25):** preserve Apply-time regeneration against the current script and plan against current actions. Preserve Stop/Replace/Merge, endpoint behavior and one atomic history edit; do not add a stale-preview rejection for the existing synchronous Apply flow. |
| Playback process ownership | Current source uses mpv: launch starts paused at 1x; matching-pipe attach preserves an owned process; other attach replaces it; detach leaves the owned process running; shutdown kills only owned mpv. Future hosts may support multiple player implementations. Existing tests do not exercise real process ownership. | **Resolved for M5 (2026-12-26):** a player-neutral PlaybackWorkflow owns attach/launch transitions, playback identity, pending seeks, cancellation, and process cleanup. Player-specific adapters provide IPC and owned-process operations. Preserve current mpv ownership rules and confirm them in a real-mpv trial. |
| Shutdown ordering | Accepted close saves settings, removes the message filter, then shuts playback down; declined dirty close leaves the app active. | **Close admission resolved for M4 (2026-12-26); playback cleanup resolved for M5 (2026-12-26):** invalidate generations and cancel pending work first, then dispose IPC and clean up an owned process. Cleanup is idempotent, logs failures, continues remaining cleanup, and never terminates an external process. |
| Meaning of “group” | No multi-selection/group-edit feature exists. One completed drag and one atomic pattern replacement each produce one history entry. | **Resolved for M3 (2026-12-25):** preserve this meaning and do not introduce multi-action selection as part of extraction. |

### Close-admission decision (2026-12-26)

Keep the staged close flow. The GUI requests shutdown; if the document is dirty, the session reports that a save decision is needed and remains active. The GUI presents its existing save/discard/cancel choice and sends the result back. Cancel leaves the session alive; accepted close proceeds through shutdown. Do not add an `ignoreDirty` shortcut to the initial request. An autosaving host can save successfully before requesting shutdown.

### M4 document and settings decisions (2026-12-26)

- Preserve characterized New/Open/Save behavior: ask before replacing dirty content, ask before showing the Open chooser, and leave the current document/path/checkpoint unchanged on chooser cancel, load failure, save cancel, or save failure. Empty documents, unknown JSON properties, and atomic file writes remain supported.
- The document workflow/session owns the document path, dirty fact, and saved checkpoint. MainForm owns dialogs and prompt presentation and passes explicit paths and answers. Dirty state is data; a host chooses whether to show a marker, prompt, or autosave.
- Keep PatternInsertionDialog and PatternConflictDialog preferences durable when changed, matching current behavior. Keep EditorSettings close-time persistence best-effort after accepted close; a canceled close does not persist close-time settings.
- An autosaving host saves before requesting shutdown. Failed autosave leaves the document dirty and the host decides how to proceed.

### M5 playback decisions (2026-12-26)

- A player-neutral PlaybackWorkflow owns player launch/attach/detach transitions, playback identity, pending seeks, cancellation, and process cleanup. EditorSession coordinates the workflow and publishes playback state; MainForm translates UI input and renders state. Multiple player implementations should fit behind player-specific adapters without changing session ownership.
- Inject player-specific transport and process operations, including launch, liveness checks, and termination. Keep current mpv IPC behavior in Common `MpvSession`; use the process seam to test owned-process behavior without launching real mpv.
- Preserve ownership behavior: launch starts an owned process paused at 1x; attaching to its matching pipe keeps that process; attaching to a different pipe replaces the connection and cleans up the prior owned process; detach disposes IPC but leaves an owned process running; shutdown terminates only an owned process.
- On replacement or shutdown, invalidate generations and cancel pending work before disposing IPC and cleaning up the owned process. Cleanup is idempotent; log errors and continue other cleanup; never terminate an external process.
- Confirm launch, matching-pipe attach, external attach, detach, replacement, and shutdown against real mpv during integration. Mocked IPC tests do not establish process ownership behavior.

### M3 decisions (2026-12-25)

- Preserve the existing action-index selection behavior and remapping outcomes; do not add stable action IDs.
- Keep drag preview local to TimelineControl. Cancel restores the pre-drag actions; document replacement during a drag cancels it; completed edits create one history entry.
- Keep “group” scoped to one completed drag or one atomic replacement. Do not add multi-selection.
- Regenerate the pattern at Apply time against the current document and plan against its current actions, matching the current synchronous workflow.

### Recorded verification gaps

- No editor regression currently pins Open chooser cancellation, Open failure preserving current state, saved-path startup, Save/Save As cancellation, failed-save path/checkpoint preservation, or settings persistence on close. Source behavior is recorded in M1.5; add focused tests when document/settings ownership moves.
- Pattern helper tests cover candidate planning, but no editor-level test pins dialog-to-commit integration, persisted choices, or the single history entry.
- M5.3 added deterministic named-pipe tests for launch defaults, owned/external process cleanup, playback observations, stale callback rejection, and direction/speed ordering. No real mpv trial has run; keep that as an integration check.
- Selection has no headless document-workflow test because it is currently owned by TimelineControl. M3 must add session-level coverage for remapping and undo/redo selection.

No contract is selected here for the remaining M3–M5 choices. Resolve each as its implementation boundary is introduced, recording any intentional behavior change and its test evidence. M2 choices are recorded below.

### M2 decisions (2026-12-22)

The following M2 contracts are selected so implementation can start. In plain terms: the app creates one session, views receive read-only updates on the UI thread, and old asynchronous results cannot overwrite newer state.

| Area | Selected contract |
| --- | --- |
| Composition | Add an application-level composition object that creates exactly one editor session and owns its lifetime. Inject the dispatcher and external dependencies through the composition/session constructor or factory so tests can use controlled fakes without creating WinForms. Views receive the existing session; they do not create their own. |
| Dispatcher and views | Follow HandySync’s dispatcher pattern: serialize short state commits, deliver view notifications on the application UI context, and let playback/file async work continue without synchronously waiting for UI delivery. Register views with the session and allow visibility/disposal to control presentation updates; hiding a view must not pause or recreate the session. A disposed view receives no later callbacks. |
| Published state | Publish read-only, versioned state records. Give document content its own revision/payload, rebuilt only when a document edit or replacement commits; publish changing playback observations separately or as a lightweight projection that references the same document payload. Include document path/identity, selection, history/dirty capabilities, playback observations and command availability as needed by views. Never expose the mutable Funscript or ActionHistory to views. |
| Stale update rejection | Use monotonically increasing document and playback generations. Async work captures the relevant generation and session identity before it starts; its result may commit only if those still match and shutdown has not begun. A global state revision orders published snapshots, while domain generations decide whether a delayed result is still valid. |

This applies the same UI-thread delivery and registered-view lifetime approach as HandySync, while choosing a document-specific immutable payload to avoid copying actions on every playback update. The exact editor type and property names may follow implementation style; the ownership and freshness rules above are the contract.

```mermaid
flowchart TD
    Form[MainForm: dialogs, input, presentation] -->|explicit commands| Session[Editor session]
    Timeline[TimelineControl: drawing, geometry, gestures] -->|semantic edit/navigation commands| Session
    Session --> Editing[Editing and history workflow]
    Session --> Document[Document workflow]
    Session --> Playback[Playback workflow]
    Editing --> Model[Common Funscript and ActionHistory]
    Document --> Model
    Playback --> Mpv[Common MpvSession]
    Session -->|immutable state and diagnostics| Form
    Session -->|immutable timeline state| Timeline
```

## State and command boundary

The session projection should cover document identity/path, immutable or safely read-only action data needed by views, selection by logical action identity/index, history capabilities, dirty/saved state, pattern-relevant state, playback identity/observations, and command availability. No view control property is an application fact. If snapshotting the full action collection on every playback update is too costly, separate document revision/data from frequently changing playback state and reuse the immutable document payload until an edit/load commits.

Commands take explicit semantic inputs: open/save paths, discard-prompt decisions, action timestamp/value or gesture result, pattern parameters and selected conflict policy, transport target and speed. Textboxes and dialogs are input adapters. Command admission and stale-result checks use captured document/playback generations, not current control contents.

Logical selection belongs to the session; pixel position, drag-preview geometry, hover, viewport and follow anchor remain timeline presentation. A completed drag submits one edit and produces one history entry. A canceled gesture or no-op produces none. Keyboard/value-bar insertion, mouse edits, pattern insertion and undo/redo must converge on the same authoritative edit/history path.

Document load/new establish a new document and history baseline only when admitted. Save writes a captured document candidate to the requested path and marks the saved checkpoint only on successful persistence for the still-current document revision. Failed or canceled operations preserve the existing document/path/dirty state. Unsaved-change prompts remain in the form, but the session receives the user's answer and owns whether the requested transition proceeds.

Playback commands capture the current `MpvSession` identity and relevant generation before awaiting IPC. Completion, error reporting and UI publication are ignored when the session was detached/replaced or the app is closing. Preserve owned-player versus external-player cleanup; detaching the editor from an externally managed player must not terminate it. Preserve queued seek verification/retry and keyboard-speed ordering, including external mpv observations.

## Migration and compatibility

Keep existing public/editor behavior while migrating callers by slice. The production path must use the new owner before old mutation methods/events are removed. Tests should move to session/service commands where possible; keep UI tests for rendering and input translation. Temporary adapters are allowed only while a real caller remains and must be deleted in the milestone that removes that caller.

Before selecting exact interfaces, M1 inventories every production caller/test dependency and characterizes behaviors that are not fully specified by the architecture. Do not weaken existing tests or replace delayed/stale-operation cases with success-only mocks. Permanent architecture will be updated only after the implemented ownership and remaining view responsibilities are confirmed.
