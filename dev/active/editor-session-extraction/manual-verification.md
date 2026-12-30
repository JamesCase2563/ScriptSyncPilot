# Manual verification

Date: 2026-12-30

## File Workflows — Passed

The user reports that all File Workflows checks passed.

- [x] Open a script, edit it, and confirm the title shows the document as dirty.
- [x] Save and confirm the dirty marker clears; use Save As and confirm the new path is shown.
- [x] Save to an invalid or unwritable path and confirm the current path and dirty state are preserved.
- [x] Cancel Open, Save As, and the unsaved-change prompt; confirm the current document remains unchanged.

## Editing and history — Passed

The user reports that all Editing and history checks passed.

- [x] Insert a point using the value bar and top-row position keys.
- [x] Insert at an existing timestamp and confirm it replaces the point without creating a duplicate.
- [x] Drag a point and undo once; confirm the completed drag is one undoable edit.
- [x] Delete a point, undo, and redo; make a new edit after undo and confirm redo is invalidated.
- [x] Try a no-op edit and confirm it does not mark the document dirty.

## Current-point ring — Passed

The user reports that the current-point ring now looks correct.

- [x] When the playhead is exactly on an action timestamp and no player frame rate is available, verify that the current point displays its extra ring. The timeline uses an exact-timestamp fallback for this case; `PointOnExactPlayheadTimestampGetsRingWhenFrameRateIsUnavailable` passes.

## Pattern behavior — Passed

The user reports that all Pattern behavior checks passed.

- [x] Open the pattern dialog, preview and insert a pattern, then undo once.
- [x] Check Stop, Replace, and Merge with conflicting points, including boundary points.
- [x] Cancel a conflict dialog and confirm the document is unchanged.

## Keyboard and timeline — Passed

The user reports that all Keyboard and timeline checks passed.

- [x] Check top-row position keys while the timeline is focused and while another control is focused.
- [x] Check point navigation, click-to-seek, zoom, horizontal pan, and playback follow.
- [x] On a dirty document, start dragging a point, keep the mouse button held, press Ctrl+N, then choose **No** in the discard prompt. The current document stays open and the drag reverts. A clean document opens a new document without prompting. Escape does not currently cancel a drag.

## Playback and ownership — Passed

The user reports that all Playback and ownership checks passed.

- [x] Launch mpv from the editor; check paused 1x startup, play/pause, time seek, frame step, and speed changes.
- [x] Attach to an externally managed mpv; check position, duration, pause, and speed observations.
- [x] Detach and close the editor while attached externally; confirm the external mpv remains running.
- [x] Detach from an editor-launched mpv and confirm it remains running; close the editor and confirm the owned process is cleaned up.
- Not applicable: FunscriptEditor controls video playback and does not send commands to a physical device. Hardware output behavior belongs to the relevant player/device integration, outside this editor check.

For any future checks, record Pass, Fail, or Not available and include visible error text when applicable.
