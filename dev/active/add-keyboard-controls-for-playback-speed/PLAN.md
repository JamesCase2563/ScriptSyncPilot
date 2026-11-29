# Add Keyboard Controls for Playback Speed

**Status** · In Progress

**Affected project** · FunscriptEditor

Let authors change video playback speed from the timeline so they can slow down for tempo taps and speed up for movement marking without moving focus to the playback-rate control. [Issue #73](https://github.com/JamesCase2563/ScriptSyncPilot/issues/73) · [Scripting workflow](../../../docs/scripting-workflow.md)

## Proposed behavior

| Key with timeline focus | Action |
| --- | --- |
| Up | Increase playback speed by 0.05×, up to the current maximum speed. |
| Down | Decrease playback speed by 0.05×, down to the current minimum speed. |

- Use the same two-decimal step and limits as the existing speed input. For example, a configured rate of 1.234× starts from 1.23× for keyboard stepping, so Up requests 1.28×. Clamp an in-range step at the current minimum or maximum. A step farther outward keeps the current rate and needs no write.
- Keep showing the actual configured rate if an external mpv rate is outside the editor's range. An inward step returns to the nearest current supported limit. An outward step keeps the actual current rate.
- Enable the speed change once the attached player has reported its rate, during playback or while paused. Before that, Up and Down are harmless while the timeline has focus. Rapid presses and normal key repeat should accumulate against the latest requested rate while mpv reports back.
- Match unmodified Up and Down only. Preserve Ctrl+Up/Down for point navigation, Ctrl+Enter for the selected point, and Left/Right with its existing frame and relative-seek modifiers. Text fields, numeric controls, sliders, and dialogs keep their native arrow behavior.
- Keep the existing **Player rate** readout driven by observations from the current mpv session. A speed change preserves playback pause state, media position while paused, and script actions, selection, zoom, and edit history.

## Milestones

### 1. Route the keys and reuse playback controls

- [x] Add plain Up/Down to the timeline's WinForms input-key routing. Handle them in the timeline playback context and suppress further processing once handled.
- [x] Keep speed adjustment in `MainForm` and reuse the existing speed input settings, `SetPlaybackSpeedAsync`, and current-session observation and error handling. Keep the mpv command in the existing session API.
- [ ] Track the latest keyboard target while writes or observations are pending. Keep rapid input ordered, use bounded pending state, and prevent an intermediate observation from losing later steps. Rebase on a later external rate and clear pending keyboard state on failure, detach, or replacement. A newer spinner change or 1× reset should take precedence over queued keyboard changes.
- [ ] Add an Up/Down shortcut hint to the existing speed controls and document the shortcut in the editor architecture after implementation.

### 2. Verify and close

- [ ] Add focused editor tests for keyboard routing, stepping, boundaries, and delayed observations, using existing WinForms and playback-speed tests as a starting point.
- [ ] Run the focused tests and the Release build and solution suite. Smoke-test the keyboard workflow in the editor with mpv.
- [ ] Record results and any gaps in [VERIFICATION.md](VERIFICATION.md), then record the implementation PR and archive the work folder when complete.
