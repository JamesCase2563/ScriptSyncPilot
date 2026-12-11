# Issue 64: Minimal always-on-top GUI mode

## M1. Characterize the existing window

- [x] Identify the HandySync `MainForm` layout and current controls.
- [x] Identify the controls required in minimal mode: horizontal Offset and vertical Stroke Range.
- [x] Identify the minimal status indicators: Attached/Detached, Connected/Disconnected, and Playing/Paused.
- [x] Confirm that connection key, IPC pipe, funscript path, log, and waveform are excluded from minimal mode.
- [x] Confirm that MainForm currently owns mpv, Handy, timers, device writes, polling, and shutdown.

## M2. Add the minimal-mode state machine

- [x] Add an idempotent minimal-mode state machine.
- [x] Capture and restore window bounds.
- [x] Capture and restore window state.
- [x] Capture and restore prior `TopMost` state.
- [x] Capture focus intent and restore focus when leaving minimal mode.
- [x] Make enter, exit, and reset safe during close and disposal.
- [ ] Add the user-facing command and shortcut to enter/exit minimal mode.

## M3. Establish the shared session boundary

- [x] Add `HandySyncSessionState` with immutable view-state snapshots.
- [x] Add `IHandySyncSessionHost` for UI dispatch, settings/script access, status, logging, and control updates.
- [x] Add `IHandySyncSessionView` for state and log notifications.
- [x] Make MainForm implement the host and view contracts.
- [x] Add controller view attach/detach and state publication.
- [x] Add the shared command boundary for mpv, Handy, offset, and stroke actions.
- [x] Move session resources into `HandySyncSessionController`: mpv, Handy client, timers, cancellation, gates, and disposal.
- [x] Move offset/stroke write debouncing and API execution into the controller.
- [x] Add focused state/view boundary tests.

## M4. Extract the remaining device lifecycle

- [x] Move device-poll scheduling, busy-state protection, and command-gate ownership into the controller.
- [x] Move device-polling logic and value-adoption decisions into the controller.
- [x] Route offset, stroke, and temperature results back through `IHandyDevicePollHost`.
- [x] Define `DevicePollSnapshot` and `IHandyDevicePollHost` for poll state, adoption, temperature, and failure callbacks.

### M4.3. Prepare the Handy connection boundary

- [x] Define an `IHandyConnectionHost` for connection-key access, script access, settings, status, logging, and connection-control updates.
- [x] Define immutable connection/setup state published by the controller.
- [x] Make MainForm implement the connection host without changing normal-mode behavior.
- [x] Add focused tests for connection-host callbacks and stale-client state.

### M4.4. Move connection setup

- [x] Move connection-key/script validation and Handy client creation into the controller.
- [x] Move client replacement and stale-client identity/generation checks into the controller.
- [x] Move firmware validation and capability gating into the controller.
- [x] Move clock-offset measurement into the controller.
- [x] Preserve connection cancellation and failure reporting.

### M4.5. Move script setup and upload

- [x] Move current script version and installed-client/version tracking into the controller.
- [x] Move CSV upload and HSSP setup into the controller.
- [x] Preserve script replacement behavior and stale-script rejection.
- [x] Preserve setup ordering and device-command gate ownership.
- [x] Add focused tests for script setup cancellation and replacement.

### M4.6. Move disconnect and teardown

- [x] Define `IHandyDisconnectHost` for disconnecting, completed, pending, and failure UI updates.
- [x] Move disconnect initiation and pending-request cancellation into the controller.
- [x] Move disconnect drain and timeout handling into the controller.
- [x] Move deferred teardown and client disposal into the controller.
- [x] Make disconnect idempotent and safe during shutdown.
- [x] Preserve device-stop behavior when an installed script belongs to the disconnecting client.
- [x] Add focused tests for normal, timed-out, canceled, and repeated disconnects.

Recommended order:
1. M5 - Extract mpv lifecycle.
2. M6 - Complete controller-owned shutdown and teardown.
3. M4.7.2 - Remove remaining device-lifecycle compatibility properties.
4. M5.6 - Remove the remaining MainForm mpv lifecycle compatibility properties.
5. M6.5 - Run the full HandySync test suite after lifecycle extraction.
5. M7 - Build MinimalForm.
6. M8 - Integrate and verify.

### M4.7. Complete device lifecycle cleanup

- [x] M4.7.1 Preserve cancellation, stale-client rejection, and disconnect teardown behavior across all migrated paths.
- [ ] M4.7.2 Remove MainForm compatibility properties after device lifecycle migration.
- [ ] M4.7.3 Run the full HandySync test suite.

#### M4.7.2
- [ ] Remove the remaining MainForm device-state forwarding properties.
- [ ] Migrate legacy MainForm polling, firmware, and script-setup test calls to controller APIs.
- [ ] Replace reflection-based test setup with controller test hosts/seams.
- [ ] Remove obsolete MainForm-only tests once equivalent controller tests exist.
- [ ] Run the full 307-test suite and resolve remaining behavioral failures.
- [ ] Mark M4.7.2 complete only after the suite passes.

## M5. Extract the remaining mpv lifecycle

- [x] Define the final controller host callbacks for playback UI updates.
- [x] Move mpv attach/detach implementation into the controller.
- [x] Move play/pause and transport commands into the controller.
- [x] Move seek, synchronization, and playback-state publication into the controller.
- [x] Preserve stale-session rejection and transition ordering.
- [ ] Remove MainForm mpv lifecycle compatibility properties.

## M6. Complete shared shutdown ownership

- [x] Define `IHandyShutdownHost` and the controller shutdown result contract.
- [x] Move shutdown and teardown sequencing fully into the controller.
- [x] Make shutdown idempotent when either form closes.
- [x] Ensure timers, clients, gates, and cancellation sources are released exactly once.
- [ ] Run the full HandySync test suite after lifecycle extraction.

## M7. Build MinimalForm

- [ ] Add a separate `MinimalForm` owned by the main application window.
- [ ] Keep MainForm and MinimalForm as views; neither owns session lifecycle.
- [ ] Show the horizontal Offset slider without a numeric value label.
- [ ] Show the vertical Stroke Range slider without a numeric value label.
- [ ] Keep the sliders in their existing directions.
- [ ] Add self-drawn red/green status circles.
- [ ] Display `Attached`/`Detached` beside the first indicator.
- [ ] Display `Connected`/`Disconnected` beside the second indicator.
- [ ] Display `Playing`/`Paused` beside the third indicator.
- [ ] Add an obvious way to leave minimal mode.
- [ ] Set `TopMost` only for MinimalForm while minimal mode is active.
- [ ] Keep MinimalForm synchronized with shared session state.

## M8. Integrate and verify

- [ ] Open and close MinimalForm without duplicating sessions, timers, or handlers.
- [ ] Verify offset and stroke changes work from MinimalForm.
- [ ] Verify Attached/Connected/Playing indicators update accurately.
- [ ] Verify play/pause and connection actions remain functional.
- [ ] Verify MainForm and MinimalForm preserve the same session and device state.
- [ ] Verify closing either form performs coordinated shutdown exactly once.
- [ ] Add automated tests for mode transitions, shared commands, state publication, and shutdown.
- [ ] Run the complete solution build and test suite.
