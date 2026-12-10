# Issue 64: Minimal always-on-top GUI mode plan

## Milestones

### M1. Characterize the current window — complete

- [x] Identified the single HandySync `MainForm` and its current layout: connection/configuration table, mpv/Handy action row, bottom waveform, and lower log.
- [x] Identified the essential compact control set: horizontal offset slider, vertical stroke-range slider, three red/green attached/connected/playing indicators, and mode exit/toggle.
- [x] Confirmed there is no current `TopMost` handling or separate utility window.
- [x] Confirmed HandySync MainForm owns mpv, playback, script, Handy client, slider writes, polling, and shutdown lifecycle; `FormClosing` persists settings and performs async cleanup.
- [x] Confirmed minimal mode must preserve existing control instances and session state.

### M2. Add the mode state machine

- [x] Add an explicit minimal-mode state owned by MainForm through `MinimalModeStateMachine`.
- [x] Centralize enter and exit operations; toggle/menu wiring remains part of M3.
- [x] Capture/restore bounds, window state, focus intent, and prior `TopMost` state.
- [x] Make transitions safe when repeated, closing, or disposed.

### M2.5. Extract shared session behavior before adding MinimalForm

- [x] Identify the shared indicator state required by both forms: mpv attached, Handy connected, and playback active.
- [x] Add a focused `HandySyncSessionController` command boundary for attach/detach, connect/disconnect, play/pause, offset, and stroke-range changes.
- [ ] Move the underlying Handy/mpv async lifecycle implementations out of MainForm into the controller.
- [x] Add a focused `HandySyncSessionState` read-only publisher for shared view state.
- [ ] Keep one owner for the Handy client, MpvSession, timers, device writes, and shutdown.
- [ ] Bind MainForm to the shared component without changing existing normal-mode behavior.
- [ ] Define MinimalForm as a view over the shared component; it must not duplicate session or background work.

### M3. Build the compact layout

- [ ] Add a separate `MinimalForm` owned by the application/main window.
- [ ] Add the View-menu command and shortcut to open/close `MinimalForm`.
- [ ] Reuse shared controls/state behavior where practical; do not create a duplicate mpv or device session.
- [ ] Keep the horizontal offset slider, vertical stroke-range slider, three self-drawn status indicators, and an obvious exit command visible; omit slider value labels.
- [ ] Set `TopMost` only during minimal mode and restore it afterward.

### M4. Add automated coverage

- [ ] Test toggle idempotence and restoration of normal mode.
- [ ] Test that entering minimal mode sets `TopMost` and leaving restores the prior value.
- [ ] Test that script history, timeline state, playback session references, and device state are preserved.
- [ ] Test repeated enter/exit and close during/after minimal mode.
- [ ] Test indicator text transitions: `Attached`/`Detached`, `Connected`/`Disconnected`, and `Playing`/`Paused`.
- [ ] Test that no numeric offset or stroke-range value labels appear in minimal mode.
- [ ] Test menu/shortcut routing and accessible labels for the mode and exit affordance.

### M5. Manual verification

- [ ] Run the editor with a video and script loaded, enter minimal mode, and verify the compact window stays above mpv and other windows.
- [ ] Exercise play/pause, seeking, script-point navigation, timeline editing, and device controls where visible.
- [ ] Toggle repeatedly, resize/move the window, minimize/restore it, and close the editor.
- [ ] Confirm normal mode restores the prior layout and window behavior.

## Acceptance criteria

- [ ] Minimal mode is discoverable from the View menu and has a documented shortcut.
- [ ] The compact window remains above other windows while active.
- [ ] The essential controls remain functional.
- [ ] Entering/leaving does not reset media, script, undo history, mpv, or device state.
- [ ] Repeated toggles do not duplicate controls, handlers, sessions, or background work.
- [ ] Automated tests and the relevant solution build pass.
