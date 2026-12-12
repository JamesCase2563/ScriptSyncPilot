# Issue 64: Minimal always-on-top GUI mode

## Problem

The editor is useful while another application owns most of the screen, but the full editor window consumes space and can be hidden behind the player. Add a small, always-on-top mode that keeps the essential authoring controls visible without changing the existing editor workflow.

## Goals

## M1 characterization of the current window

The relevant current window is the HandySync application's single `ScriptSyncPilot.HandySync.MainForm`, not the separate Funscript Editor window. There is no secondary utility window and no existing `TopMost` state or window-mode abstraction.

The current HandySync constructor builds a top `TableLayoutPanel` with connection key, mpv IPC pipe, funscript path, horizontal offset slider, and vertical stroke-range slider. A button row below contains mpv attach/detach/play/pause, Handy connect/disconnect, speed-color preferences, and textual status. A waveform is docked at the bottom and a multiline log fills the remaining lower area.

HandySync MainForm owns the mutable session state: `MpvSession`, loaded `Funscript`, Handy client, device command/session gates, slider write state, polling timers, HSSP readiness, mpv attachment/playback state, and settings. Its existing asynchronous `FormClosing` handler persists settings and performs orderly Handy/mpv shutdown. Minimal mode must change only presentation/window state and preserve these objects.

The requested compact control set is the existing horizontal offset slider and existing vertical stroke-range slider, kept in their current directions. Beside the stroke slider and below the offset slider, reserve a compact status rectangle containing three self-drawn indicator buttons/controls:

```text
 -------------------- (offset)
 | ● Attached
 | ● Connected
 | ● Playing
 (stroke range)
```

The indicators are self-drawn red/green circles with state-dependent text beside each circle: `Attached`/`Detached`, `Connected`/`Disconnected`, and `Playing`/`Paused`. Their accessible names communicate the same states. Slider values are not displayed in minimal mode. Connection key, IPC pipe, funscript path, log, waveform, file/script controls, and other normal-mode configuration do not appear in minimal mode.

- Provide an explicit way to enter and leave a minimal GUI mode.
- Keep the minimal window above other application windows while enabled.
- Preserve the existing playback/session, timeline, script, and HandySync state.
- Make the mode reversible without reopening the video, script, or device connection.
- Keep the mode usable with keyboard and mouse input and accessible labels.

## Non-goals

- Replacing the existing editor layout.
- Creating a second editor or playback session.
- Making the entire application always-on-top by default.
- Adding a new synchronization protocol or changing mpv ownership.

## Proposed behavior

HandySync MainForm provides a Minimal mode button beside Speed colors, with Ctrl+Shift+M as its shortcut. Entering the mode hides MainForm and shows its owned MinimalForm. The compact view contains the horizontal Offset slider, vertical Stroke Range slider, and three status/action buttons in a 220 × 132 logical-pixel client area. The window X, Escape, or Ctrl+Shift+M restores MainForm without ending the session. There is no Full view button or View menu.

MinimalForm uses 30% opacity normally and 70% while the pointer is over its controls or title bar. One view-owned 100 ms timer checks the pointer position; it runs only while MinimalForm is visible and is disposed with the view. Session polling and synchronization timers remain owned by the shared controller.

The compact window retains its last position when switching modes. Its X/Y screen coordinates are stored in settings on normal application shutdown and restored on the next launch; every entry clamps the window to an available monitor's working area. Without saved coordinates, the first entry starts near MainForm. Window mode itself is not persisted.

Both windows accept Space for play/pause and Left/Right for -/+5-second relative seeks, Up/Down for +60/-60-second seeks. Held Space does not repeatedly toggle playback. Editable text fields retain normal typing/navigation, and focused device sliders retain arrow adjustment; playback shortcuts use the shared controller and existing mpv session.

Space on a focused stroke-range slider switches the active endpoint instead of toggling playback. The shortcut router excludes both key-down and character messages for that case, and the compact slider tooltip documents the endpoint-selection key.

The state buttons toggle mpv attachment, Handy connection, and video play/pause through the shared controller. Each button draws a red or green circle beside its state text. Published state includes slider values, slider availability, and action availability. Polling respects active slider adjustments in either view.

MinimalForm owns tooltips for both sliders and all three state buttons. Slider tips show current offset in milliseconds and stroke endpoints in percent, plus adjustment guidance/availability. Button tips show the current state and the next action, or indicate unavailable/pending/closing. Background panels expose a summary so unavailable controls' states remain discoverable when Windows routes hover events to their parent. Tooltip text follows published session state; unchanged text is not reset on every publication. This adds no MainForm tooltips.

Both HandySync views accept a single existing `.funscript` or `.json` file dropped on the form or its child controls. The view adapter translates the drop into the existing script-opening workflow, preserving the active mode and session. Invalid contents leave the previous script loaded; unsupported, missing, multiple, or non-file drops are rejected, as are drops during shutdown. Loading while ready uses the existing script-replacement/upload path.

## Form and shared-logic architecture

`MinimalForm` should be a second view, not a second owner of HandySync behavior. Any state or functionality required by both forms must be extracted from `MainForm` into a shared session/controller component (or similarly focused services), including slider value updates, mpv attach/playback state, Handy connection state, and the state notifications used by the indicators. The shared component owns the existing client/session/timer lifecycles and exposes commands plus read-only state/events to both views.

`MainForm` and `MinimalForm` each own only their controls, layout, and view-specific event wiring. Neither form may create a second `MpvSession`, Handy client, polling loop, or competing write path. Closing either view must be coordinated by the application owner so closing the main window also closes the minimal view and shuts down the shared session exactly once.

The extraction is deliberately phased. First establish an `IHandySyncSessionHost` boundary for UI dispatch, settings, script access, status/log reporting, and control updates. Then move device lifecycle and script setup, followed by mpv lifecycle and synchronization, and finally shutdown/teardown. Each phase must preserve cancellation, stale-session rejection, and normal-mode behavior before the next phase begins.

Playback migration now has one production implementation: resumes after connection and script replacement call `SessionController.HandleMpvPauseChangedAsync`. MainForm's old mpv lifecycle, transport, pause/position/rate/sync, failure, and generation/timing handlers were removed, and playback tests target controller APIs. The controller no longer accepts playback fallback delegates to MainForm. Its failure policy retains timeout/cancellation distinctions and the non-1x stop-failure warning; queued view updates retain session identity.

MinimalForm sets `TopMost = true` while minimal mode is active. MainForm retains its captured window state. Entering and leaving the mode reuses the same compact view and shared session. Closing MinimalForm hides it and restores MainForm. Closing MainForm uses the application shutdown path, including settings-save retry, and disposes both views. The mode is cleared on application close and is not persisted.

## State and lifecycle

- Capture the normal window bounds, layout visibility, and `TopMost` value before entering minimal mode.
- Use `RestoreBounds` when MainForm is maximized or minimized, preserving its normal restore geometry independently of the captured window state.
- Apply the compact layout and `TopMost = true` on the UI thread.
- Restore the captured state when leaving minimal mode, including the prior `TopMost` value.
- If the window is minimized, closing, or disposed during a transition, avoid restoring stale controls or starting new work.
- Existing playback and device callbacks continue to target the same form/session generation.

## UI and interaction

- Provide a clearly labeled MainForm button: `Minimal mode`.
- Use the same command for button activation and the Ctrl+Shift+M keyboard shortcut.
- Use the compact window's X, Escape, and Ctrl+Shift+M to return to MainForm.
- Show a compact status indication that the mode is active.
- Preserve focus where possible when switching layouts.

## Alternatives considered

- A separate owned topmost view is the selected design. Both forms share the controller and its published state.
- Always-on-top as a global preference: rejected because it changes window behavior unexpectedly for normal editing.
- OS-level pinning only: insufficient because it does not reduce the editor footprint.

## Risks

- Layout recreation can lose focus or leave controls with stale event handlers; use one owner for mode transitions and test repeated toggles.
- Topmost restoration can overwrite a user-selected state; capture and restore the prior value rather than forcing `false`.
- A compact view can hide functionality users still need; keep the normal mode one action away and avoid changing model/session state.
