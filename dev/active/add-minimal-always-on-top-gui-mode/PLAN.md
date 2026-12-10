# Issue 64: Minimal always-on-top GUI mode plan

## Milestones

### M1. Characterize the current window — complete

- [x] Identified the single `MainForm` and its docked layout: MenuStrip, files bar, transport bar, zoom bar, fill timeline, bottom filmstrip, timeline footer, and bottom log.
- [x] Identified the essential compact control set: timeline, time readout, play/pause, frame/second stepping, script-point navigation, and mode exit/toggle.
- [x] Confirmed there is no current `TopMost` handling or separate utility window.
- [x] Confirmed MainForm owns mpv, playback, script/history, timeline, and filmstrip lifecycle; `FormClosing` persists settings and shuts down playback.
- [x] Confirmed minimal mode must preserve existing control instances and session state.

### M2. Add the mode state machine

- Add an explicit minimal-mode state owned by MainForm.
- Centralize enter, exit, and toggle operations.
- Capture/restore bounds, visibility/layout state, focus, and prior `TopMost` state.
- Make transitions safe when repeated, closing, or disposed.

### M3. Build the compact layout

- Add the View-menu command and shortcut.
- Reuse existing controls where practical; do not create a duplicate mpv or device session.
- Keep transport, current position, navigation, timeline, and an obvious exit command visible.
- Set `TopMost` only during minimal mode and restore it afterward.

### M4. Add automated coverage

- Test toggle idempotence and restoration of normal mode.
- Test that entering minimal mode sets `TopMost` and leaving restores the prior value.
- Test that script history, timeline state, playback session references, and device state are preserved.
- Test repeated enter/exit and close during/after minimal mode.
- Test menu/shortcut routing and accessible labels for the mode and exit affordance.

### M5. Manual verification

- Run the editor with a video and script loaded, enter minimal mode, and verify the compact window stays above mpv and other windows.
- Exercise play/pause, seeking, script-point navigation, timeline editing, and device controls where visible.
- Toggle repeatedly, resize/move the window, minimize/restore it, and close the editor.
- Confirm normal mode restores the prior layout and window behavior.

## Acceptance criteria

- Minimal mode is discoverable from the View menu and has a documented shortcut.
- The compact window remains above other windows while active.
- The essential controls remain functional.
- Entering/leaving does not reset media, script, undo history, mpv, or device state.
- Repeated toggles do not duplicate controls, handlers, sessions, or background work.
- Automated tests and the relevant solution build pass.
