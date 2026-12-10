# Issue 64: Minimal always-on-top GUI mode

## Problem

The editor is useful while another application owns most of the screen, but the full editor window consumes space and can be hidden behind the player. Add a small, always-on-top mode that keeps the essential authoring controls visible without changing the existing editor workflow.

## Goals

## M1 characterization of the current window

The current UI is one `MainForm`; there is no secondary utility window and no existing `TopMost` state or window-mode abstraction.

The constructor assembles a MenuStrip, files bar, transport bar, zoom bar, central fill-docked `TimelineControl`, bottom-docked filmstrip, bottom timeline footer, and bottom multiline log. The footer contains movement/speed readouts, the speed legend, frame-step transport buttons, and previous/selected/next script-point navigation. The transport bar contains mpv launch/attach, time, speed, keypad, thumbnail/SBS, and status controls. The files bar contains video and funscript paths plus open/save/new actions.

MainForm owns the mutable session state: script and undo history, video/script paths, `MpvSession`, playback transition gate, playback controls, timeline state, and filmstrip pipeline. Its existing `FormClosing` handler confirms dirty scripts, persists settings, removes the timeline message filter, and shuts down playback. Minimal mode must change only presentation/window state and preserve these objects.

The essential compact control set is the timeline, current time, play/pause, frame/second stepping, script-point navigation, and an explicit mode exit/toggle. File management, mpv configuration, detailed readouts, speed legend, log, filmstrip, and advanced preferences can remain in normal mode.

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

The existing MainForm gains a `Minimal mode` command in the View menu, with a visible shortcut. When enabled, the form switches to a compact layout containing the controls needed during playback and authoring: transport/playback state, current position, script-point navigation, and the timeline/action editing surface. The full editor controls remain available after returning to normal mode.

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
