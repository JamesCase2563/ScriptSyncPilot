# FunscriptEditor session extraction inventory

Recorded: 2026-12-21. Branch: `issue/87-editor-session-extraction`. This is a source/call-site inventory for M1.2, not a runtime characterization or implementation decision. Search scope: `src/ScriptSyncPilot.FunscriptEditor`, relevant `src/ScriptSyncPilot.Common` types, and `src/tests/ScriptSyncPilot.FunscriptEditor.Tests`.

## Production ownership and callers

| Production component | Current ownership/call path | Extraction relevance |
| --- | --- | --- |
| `MainForm` document state | Fields `_script`, `_scriptPath`; `IsDirty` reads `_timeline.History.IsDirty`. Constructor loads settings and saved script, and calls `_timeline.LoadScript`. New/Open replace the document; Save/Save As serialize `_script`, update `_scriptPath`, then mark timeline history saved. Form close asks for discard, persists path and view settings, and shuts playback down. | Document/path/dirty/checkpoint and transition policy are application state. Keep dialogs and confirmation UI in the form; pass explicit answers and paths to the session/document workflow. |
| `MainForm` edit/history | Menus call `_timeline.Undo/Redo`; title and enabled menu items read TimelineControl history. Pattern insertion reads `_script.Actions`, asks Common for a plan, opens a conflict dialog, then calls `_timeline.ReplaceActions`. Timeline events update title and navigation UI. | Current edit truth is split between MainForm `_script` and TimelineControl `_script` reference/history/selection. Establish one authoritative document/history and route pattern application through the same edit command. |
| `TimelineControl` document mutation | Owns `_script`, `History`, `_selectedIndex`, and `_dragBefore`. It loads/resets history, records `ActionEdit` deltas, handles insert/move/delete, undo/redo, and atomic replacement; raises `ScriptChanged`. It also navigates using selected action and playhead. | Separate logical editing/selection/history from view-only gesture and geometry. A completed drag currently records one delta at mouse-up; preserve this contract. |
| `TimelineControl` presentation/input | Owns painting, pixel/time/value mapping, hit testing, hover/readout, zoom/scrollbar, middle-button pan, drag preview/capture, playhead/follow anchor, media overlays, and keyboard message decoding. It emits seek/play-pause/keypad/readout/zoom/navigation/speed-color events. | These are view responsibilities. Mouse/key gestures should emit semantic edits/navigation/transport commands; keep pixel geometry and preview state local. |
| `MainForm` pattern path | Constructs `PatternInsertionDialog` with callbacks for current playhead/actions, insert, move-playhead, playback key handling, and timeline preview. On insert it calls `PatternGenerator.Generate`, creates `PatternInsertionPlan`, prompts via `PatternConflictDialog` when required, resolves conflict, and replaces actions. | Keep dialog parameter collection and preview rendering. Move candidate generation/planning/application admission to session/editing coordination, retaining Common's pure generator/plan. |
| Playback launch/attach | `MainForm.LaunchMpvAsync`, `OpenVideo`, `AttachExistingAsync`, and `AttachAsync` own process launch, pipe identity, transition semaphore, cancellation source, constructing/attaching `MpvSession`, event subscriptions, and cleanup. `ShutdownPlayback` decides whether to kill `_ownedMpvProcess`; an externally managed mpv is not killed. | Move orchestration, identity, cancellation, ownership and cleanup to playback workflow. Keep file picker and user-facing errors in the form. `MpvSession` remains the IPC primitive. |
| Playback commands and observations | Form handles play/pause, absolute/relative seek, frame stepping, forward/reverse, speed changes, pending seek verification/retry, keyboard-speed coalescing/generation, position/pause/duration/frame-rate/speed/disconnect events, and updates controls/timeline. Several helpers guard callbacks by `_mpv` identity and form lifetime. | Preserve stale-session guards and command ordering in playback owner; publish observations for rendering. Preserve timeline follow-anchor behavior as a view command/data contract rather than session geometry. |
| Pattern and speed dialogs | `PatternInsertionDialog` gathers generation inputs, reads current actions/playhead via callbacks, runs `PatternGenerator`, and emits preview and insertion callbacks. `PatternConflictDialog` displays the `PatternInsertionPlan`, returns Stop/Replace/Merge and merge choice, and saves choices. `MovementSpeedPreferencesDialog` gathers coloring/scale/range values. | Dialogs remain views/input adapters. Settings-write ownership and the exact request/result contracts are open for M1.5/M4 design; no dialog should mutate document/history directly. |
| Other view helpers | `TimelineWheelFilter` routes wheel input to a `TimelineControl`; `TimelineMovementReadout` is a display value; `SegmentSpeedLegend` paints scale/color. | Keep as view/input helpers unless M1 characterization finds application decisions inside them. |
| `EditorSettings` | Loads/saves its JSON best-effort. Holds last video/script paths, mpv binary/pipe, speed-color settings and pattern dialog preferences. MainForm writes last paths/speed preferences; pattern dialogs write their own preferences. | Preserve the existing settings format and best-effort behavior. Decide a single composition/persistence boundary without placing document dirty/history state in settings. |

## Common contract inventory

| Common type | Existing contract and production callers |
| --- | --- |
| `Funscript` / `FunscriptAction` | Ordered actions with millisecond timestamps and 0–100 positions. `AddOrReplace` replaces a timestamp without duplicates; `UpdateAt` re-sorts; `ReplaceActionsAtomically` validates a full strictly ordered candidate and returns false for a no-op. `ApplyEdit` validates the expected removed splice. `Load`/`Save` preserve unknown root JSON properties; Save stages and flushes a temporary file, then replaces/moves it with a narrow transient Windows retry. Current editor callers: TimelineControl edits/replacements and MainForm New/Open/Save/Save As. |
| `ActionEdit` / `ActionHistory` | `ActionEdit.Between` returns the smallest changed contiguous splice or null. `ActionHistory.Record` ignores null, adds one delta, and clears redo; Undo/Redo apply inverse/forward deltas to a supplied Funscript; saved checkpoints use non-reused entry IDs; Reset starts clean. Current production owner is TimelineControl. |
| `PatternGenerator` | Pure candidate generation from options and existing actions. Current production caller is PatternInsertionDialog. |
| `PatternInsertionPlan` | Pure conflict analysis and Stop/Replace/Merge candidate resolution, preserving section boundary actions and exposing timestamp/value collisions. Current production callers are MainForm and PatternConflictDialog. |
| `MpvSession` | Attaches to a named IPC pipe; exposes observed position, pause, duration, speed, frame rate, and disconnect events; provides attach, get-position/frame-rate, seek/relative seek, frame-step, pause, speed and play-direction commands. It does not launch mpv. Current production owner is MainForm. Dispose closes the IPC session; process ownership is held separately by MainForm. |

Existing Common implementations are to be reused. No editor-specific state, workflow, UI dispatch, process ownership, or editor policy should move into Common.

## Test dependency inventory

The test project combines editor and HandySync tests. The following editor-facing tests are coupled to views or private form/control implementation and will need deliberate migration or a retained UI test role:

| Test file | Current dependency |
| --- | --- |
| `NumericPositionEntryTests.cs` | Instantiates TimelineControl, checks keyboard insertion and timeline geometry, and invokes protected mouse/key handlers by reflection for gesture behavior. Preserve view-input tests; move action/history assertions to session/editing tests. |
| `TimelineNavigationTests.cs` | Exercises TimelineControl navigation/hit testing and keyboard/pan behavior; reflects private MainForm keypad handling and several MainForm controls. Keep UI translation/presentation tests and move logical navigation/speed decisions behind testable commands where appropriate. |
| `UserFilePreservationTests.cs` | Reflects MainForm NewScript, `_script`, `_scriptPath`, `_isClosing`, and `_wheelFilter`, plus timeline history. Split document state/persistence assertions into headless workflow tests; retain view close/focus/filter checks as UI tests. |
| `PlaybackSpeedCommandTests.cs` | Tests MainForm speed math/helpers and reflects `_mpv`, `_speedInput`, `_wheelFilter`, and `OnMpvSpeedChanged`. Move speed/order/session-identity logic tests to playback workflow; retain control synchronization/wheel-filter wiring tests. |
| `HandySyncWaveformColorTests.cs` | Contains TimelineControl rendering/color assertions; retain as presentation coverage. |
| `MpvSessionReplacementTests.cs` | Exercises actual Common mpv IPC session replacement/disposal behavior; keep as a transport/lifecycle regression and only adjust seams when ownership moves. |

MainForm construction is also used by the shared HandySync test files; those tests target HandySync forms/session and are outside issue #87's migration scope. Search found direct editor form construction in the editor-facing playback/navigation/file-preservation tests above. Common's own test project separately covers Funscript serialization/edit validation, ActionHistory delta/checkpoint semantics, pattern generation/planning, and mpv IPC; those remain in place.

## Call graph summary

```text
MainForm
  ├─ owns document/path/dirty decisions ──> Funscript + TimelineControl.History
  ├─ edit menus and gestures ─────────────> TimelineControl mutation methods
  ├─ pattern dialog ──────────────────────> PatternGenerator -> PatternInsertionPlan -> TimelineControl.ReplaceActions
  ├─ file dialogs ────────────────────────> Funscript.Load/Save + direct form state transitions
  └─ mpv UI/events/commands ──────────────> MainForm-owned MpvSession/process/generations

TimelineControl
  ├─ drawing/geometry/gestures (view)
  └─ owns Funscript reference + ActionHistory and commits edits (application state)
```

This inventory establishes M1.2's source/caller map. Behavioral characterization, exact target contracts, baseline run and implementation choices remain separate M1 tasks.
