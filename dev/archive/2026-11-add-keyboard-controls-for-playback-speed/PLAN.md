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
- [x] Track the latest keyboard target while writes or observations are pending. Keep rapid input ordered, use bounded pending state, and prevent an intermediate observation from losing later steps. Rebase on a later external rate and clear pending keyboard state on failure, detach, or replacement. A newer spinner change or 1× reset should take precedence over queued keyboard changes.
- [x] Add an Up/Down shortcut hint to the existing speed controls and document the shortcut in the editor architecture after implementation.

### 2. Verify and close

- [x] Add focused editor tests for keyboard routing, stepping, boundaries, and delayed observations, using existing WinForms and playback-speed tests as a starting point.
- [x] Run the focused tests and the Release build and solution suite. Smoke-test the keyboard workflow in the editor with mpv.
- [x] Record results and any gaps in [VERIFICATION.md](VERIFICATION.md).

### 3. Add keypad direction and speed modes

Extend the timeline workflow so the numeric keypad can select playback direction, speed mode, and a direct speed magnitude without conflicting with the existing top-row action-entry keys.

Keypad behavior (timeline-focused, unmodified NumPad keys only):

- NumPad `*` selects forward playback direction.
- NumPad `/` selects backward playback direction.
- NumPad `+` selects whole-number speed mode.
- NumPad `-` selects fractional speed mode.
- In whole-number mode, NumPad `1`–`5` select `1×`–`5×`.
- In fractional mode, NumPad `1`–`9` select `0.1×`–`0.9×`.
- NumPad `0` resets playback speed to `1×` in either mode.
- Direction and speed mode remain selected until changed, and the active direction/mode is shown beside the speed controls.

Implementation steps:

- [x] Confirm the minimum supported mpv version and expose the existing session API needed to set `play-direction` (`forward`/`backward`) without creating a second playback-control path. No project-specific mpv minimum is currently pinned; the API requires an mpv build exposing `play-direction`.
- [x] Add bounded keypad mode state in `MainForm` for direction and whole/fraction selection, with a visible indicator near the speed controls so the active mode is never implicit.
- [x] Route only unmodified numeric-keypad keys while the timeline has focus; preserve top-row numeric action insertion and native keypad behavior in text fields, numeric controls, sliders, and dialogs.
- [x] Reuse the existing speed target, observation, ordering, failure, detach, and session-replacement handling for direct keypad speed changes in both directions.
- [x] Define behavior at configured speed limits, before the first rate observation, while detached, and when reverse playback is unsupported or fails. Keep the observed rate and direction authoritative: out-of-range keypad digits are harmless, keypad writes require an observed/enabled rate, detached input is ignored, and failed direction changes do not update the displayed mode or queue a speed write.
- [x] Add focused tests for keypad routing, mode changes, direct values, direction changes, modifier/focus isolation, limits, delayed observations, failures, and session replacement.
- [x] Run the Release test/build suites and manually smoke-test forward and reverse playback with the supported mpv configuration, documenting reverse-playback limitations and results in `VERIFICATION.md`.

### 4. Verify keypad direction and speed modes

- [x] Verify NumPad `*` and `/` select forward and backward playback without affecting top-row action insertion or native keypad behavior outside the timeline.
- [x] Verify NumPad `+` and `-` select whole-number and fractional speed modes, with an always-visible direction/mode indicator.
- [x] Verify direct speed selection, configured limits, `1×` reset behavior, and harmless handling before the first player observation or while detached.
- [x] Verify reverse playback through the supported mpv `play-direction` API, including paused playback, live playback, position movement toward the beginning, and mpv configurations where reverse playback is unsupported or fragile.
- [x] Verify delayed observations, rapid mode/direction changes, write failures, detach, session replacement, and precedence of spinner/reset controls.
- [x] Run the full Release suite and record the manual forward/reverse results and accepted reverse-playback limitation in `VERIFICATION.md` before closing and archiving the work.
- [ ] Record the implementation PR and archive the work folder when complete.
