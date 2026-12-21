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

Before selecting exact interfaces, M1 will inventory every production caller/test dependency and characterize behaviors that are not fully specified by the architecture. Do not weaken existing tests or replace delayed/stale-operation cases with success-only mocks. Permanent architecture will be updated only after the implemented ownership and remaining view responsibilities are confirmed.
