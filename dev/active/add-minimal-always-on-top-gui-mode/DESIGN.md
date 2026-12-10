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
 | [minimal-mode exit]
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

The HandySync MainForm gains a `Minimal mode` command, with a visible shortcut or normal-mode command to return. When enabled, the form switches to a compact layout containing only the two device sliders and the three state indicators, plus an obvious way to leave minimal mode. The full window returns after leaving minimal mode.

## Form and shared-logic architecture

`MinimalForm` should be a second view, not a second owner of HandySync behavior. Any state or functionality required by both forms must be extracted from `MainForm` into a shared session/controller component (or similarly focused services), including slider value updates, mpv attach/playback state, Handy connection state, and the state notifications used by the indicators. The shared component owns the existing client/session/timer lifecycles and exposes commands plus read-only state/events to both views.

`MainForm` and `MinimalForm` each own only their controls, layout, and view-specific event wiring. Neither form may create a second `MpvSession`, Handy client, polling loop, or competing write path. Closing either view must be coordinated by the application owner so closing the main window also closes the minimal view and shuts down the shared session exactly once.

The extraction is deliberately phased. First establish an `IHandySyncSessionHost` boundary for UI dispatch, settings, script access, status/log reporting, and control updates. Then move device lifecycle and script setup, followed by mpv lifecycle and synchronization, and finally shutdown/teardown. Each phase must preserve cancellation, stale-session rejection, and normal-mode behavior before the next phase begins.

The form sets `TopMost = true` only while minimal mode is active. Entering and leaving the mode is idempotent, preserves the current form state, and does not create or destroy `MpvSession`, script history, or device state. The mode is cleared on close and is not persisted unless implementation evidence shows that persistence is useful and safe.

## State and lifecycle

- Capture the normal window bounds, layout visibility, and `TopMost` value before entering minimal mode.
- Apply the compact layout and `TopMost = true` on the UI thread.
- Restore the captured state when leaving minimal mode, including the prior `TopMost` value.
- If the window is minimized, closing, or disposed during a transition, avoid restoring stale controls or starting new work.
- Existing playback and device callbacks continue to target the same form/session generation.

## UI and interaction

- Add a clearly labeled View-menu toggle: `Minimal always-on-top mode`.
- Use the same command for menu activation and keyboard shortcut.
- Keep a visible exit affordance in the compact layout; keyboard escape may be supported if it does not conflict with existing editor behavior.
- Show a compact status indication that the mode is active.
- Preserve focus where possible when switching layouts.

## Alternatives considered

- A separate topmost utility window: rejected for the first implementation because it duplicates state and risks divergence from the editor session.
- Always-on-top as a global preference: rejected because it changes window behavior unexpectedly for normal editing.
- OS-level pinning only: insufficient because it does not reduce the editor footprint.

## Risks

- Layout recreation can lose focus or leave controls with stale event handlers; use one owner for mode transitions and test repeated toggles.
- Topmost restoration can overwrite a user-selected state; capture and restore the prior value rather than forcing `false`.
- A compact view can hide functionality users still need; keep the normal mode one action away and avoid changing model/session state.
