# Code Review — Keyboard Playback Speed Controls

**Status:** Current branch review complete.

## Findings

### 1. Modified Up/Down keys also adjust playback speed

**Severity:** Medium  
**Status:** Fix Proposed
**Location:** `src/ScriptSyncPilot.FunscriptEditor/MainForm.cs:1201-1205`

`OnFormKeyDown` switches on `e.KeyCode`, which excludes modifier state. Because `KeyPreview` is enabled, Ctrl+Up/Down and Shift/Alt+Up/Down reach this handler while the timeline is focused and are treated as plain arrow keys.

This can simultaneously adjust playback speed and invoke timeline point navigation or another modified-arrow command. It also violates the documented modifier isolation for the shortcut.

**Fix:** Return unless `e.Modifiers == Keys.None` before handling Up/Down. Alternatively, add explicit guard conditions to both cases.

### 2. Out-of-range observed speeds use the clamped spinner value as the keyboard baseline

**Severity:** Medium  
**Status:** Fix Proposed
**Location:** `src/ScriptSyncPilot.FunscriptEditor/MainForm.cs:1067-1072`, `1219-1221`

Mpv observations outside the configured speed range are stored in the readout but the spinner is clamped to the supported minimum/maximum. `AdjustPlaybackSpeedAsync` uses `_speedInput.Value` as the keyboard baseline, so it loses the actual observed rate.

Examples:

- At an observed 5.50x, Down should request 5.00x. The clamped baseline 5.00x instead produces 4.95x.
- At an observed 0.05x, Up should remain at 0.10x/no-op or return to the minimum. The clamped baseline 0.10x instead produces 0.15x.

**Fix:** Preserve the latest actual current-session observation separately and use it for keyboard stepping; retain the clamped spinner only for display/control purposes. Resolve outward/inward presses against the current supported limits exactly.
