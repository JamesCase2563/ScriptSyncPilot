# Code Review — Keyboard Playback Speed Controls

**Status:** Recheck complete — both findings are fixed.

## Findings

### 1. Modified Up/Down keys also adjust playback speed

**Severity:** Medium  
**Status:** Fixed
**Location:** `src/ScriptSyncPilot.FunscriptEditor/MainForm.cs:1201-1205`

`OnFormKeyDown` switches on `e.KeyCode`, which excludes modifier state. Because `KeyPreview` is enabled, Ctrl+Up/Down and Shift/Alt+Up/Down reach this handler while the timeline is focused and are treated as plain arrow keys.

This can simultaneously adjust playback speed and invoke timeline point navigation or another modified-arrow command. It also violates the documented modifier isolation for the shortcut.

**Resolution:** `OnFormKeyDown` now ignores modified Up/Down keys by checking `e.Modifiers != Keys.None` before adjusting speed. Ctrl+Up/Down remains available to `TimelineControl` point navigation.

### 2. Out-of-range observed speeds use the clamped spinner value as the keyboard baseline

**Severity:** Medium  
**Status:** Fixed
**Location:** `src/ScriptSyncPilot.FunscriptEditor/MainForm.cs:1067-1072`, `1219-1221`

Mpv observations outside the configured speed range are stored in the readout but the spinner is clamped to the supported minimum/maximum. `AdjustPlaybackSpeedAsync` uses `_speedInput.Value` as the keyboard baseline, so it loses the actual observed rate.

Examples:

- At an observed 5.50x, Down should request 5.00x. The clamped baseline 5.00x instead produces 4.95x.
- At an observed 0.05x, Up should remain at 0.10x/no-op or return to the minimum. The clamped baseline 0.10x instead produces 0.15x.

**Resolution:** `OnMpvSpeedChanged` now stores the un-clamped observed speed in `_observedPlaybackSpeed`, and `AdjustPlaybackSpeedAsync` uses that observation as the stepping baseline before the pending target or spinner value. It also rejects outward steps from observed values already outside the configured limits, while inward steps clamp to the nearest supported limit.
