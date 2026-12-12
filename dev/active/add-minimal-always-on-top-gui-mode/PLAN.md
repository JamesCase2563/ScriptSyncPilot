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
- [x] Add the user-facing command and shortcut to enter/exit minimal mode (MainForm button, Ctrl+Shift+M, Escape, and compact-window X).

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

### M4.7. Complete device lifecycle cleanup

- [x] M4.7.1 Preserve cancellation, stale-client rejection, and disconnect teardown behavior across all migrated paths.
- [x] M4.7.2 Remove MainForm compatibility properties after device lifecycle migration.
- [x] M4.7.3 Run the full HandySync test suite.

#### M4.7.2
- [x] Remove the remaining MainForm device-state forwarding properties.
- [x] Migrate legacy MainForm polling, firmware, and script-setup test calls to controller APIs.
- [x] Configure device state through the controller in tests.
- [x] Preserve existing assertions when migrating MainForm tests to controller entry points.
- [x] Run the full test project and resolve the device lifecycle regressions.

## M5. Extract the remaining mpv lifecycle

- [x] Define the final controller host callbacks for playback UI updates.
- [x] Move mpv attach/detach implementation into the controller.
- [x] Move play/pause and transport commands into the controller.
- [x] Move seek, synchronization, and playback-state publication into the controller.
- [x] Preserve stale-session rejection and transition ordering.
- [x] Remove MainForm mpv lifecycle compatibility properties.

## M6. Complete shared shutdown ownership

- [x] Define `IHandyShutdownHost` and the controller shutdown result contract.
- [x] Move shutdown and teardown sequencing fully into the controller.
- [x] Make application shutdown idempotent; closing MinimalForm returns to MainForm without shutting down the shared session.
- [x] Ensure timers, clients, gates, and cancellation sources are released exactly once.
- [x] Run the full HandySync test suite after lifecycle extraction (309 passed, 0 failed, 0 skipped).

## M7. Build MinimalForm

- [x] Add a separate `MinimalForm` owned by the main application window.
- [x] Keep MainForm and MinimalForm as views of the same session; route compact commands through the shared controller and application shutdown through the existing host.
- [x] Show the horizontal Offset slider without a numeric value label.
- [x] Show the vertical Stroke Range slider without a numeric value label.
- [x] Keep the sliders in their existing directions.
- [x] Add self-drawn red/green status circles.
- [x] Display `Attached`/`Detached` beside the first indicator.
- [x] Display `Connected`/`Disconnected` beside the second indicator.
- [x] Display `Playing`/`Paused` beside the third indicator.
- [x] Add an obvious way to leave minimal mode.
- [x] Set `TopMost` only for MinimalForm while minimal mode is active.
- [x] Keep MinimalForm synchronized with shared session state, including slider values and command availability.

## M8. Integrate and verify

- [x] Open and close MinimalForm without duplicating sessions, timers, or handlers.
- [x] Verify offset and stroke changes work from MinimalForm using a simulated Handy transport.
- [x] Verify Attached/Connected/Playing indicators update accurately.
- [x] Verify play/pause and connection actions remain functional using simulated mpv/Handy transports.
- [x] Verify MainForm and MinimalForm preserve the same session and device state.
- [x] Verify compact-window X returns to MainForm; closing MainForm shuts down both views and the shared session exactly once.
- [x] Add automated tests for mode transitions, shared commands, state publication, and shutdown.
- [x] Run the complete solution build and test suite (420 passed, 0 failed, 0 skipped; build: 0 warnings/errors).

M8 automated integration is complete on 2026-12-12. See `VERIFICATION.md` for commands, coverage, and remaining manual checks with a physical Handy, actual mpv, external windows, and multiple display scales.

## Follow-up: drag-and-drop script opening

- [x] Allow one existing `.funscript` or `.json` file to be dropped on either HandySync view, including child controls.
- [x] Reuse MainForm's existing script-load/replacement workflow without switching window mode or creating another session.
- [x] Reject unsupported extensions, multiple files, missing files, non-file data, and drops during shutdown; preserve the loaded script on invalid contents.
- [x] Add focused form-level drop tests (4 passed).
- [x] Run the complete solution build and tests after this follow-up (424 passed, 0 failed/skipped; build: 0 warnings/errors).

Manual follow-up: drag a file from Explorer onto each visible view and its sliders/status controls; when connected, verify the replacement script is uploaded and installed on the same Handy session.

## Trial follow-up: position and playback shortcuts

The user reported the full trial working on 2026-12-12, with two follow-ups: preserve the compact window's location and accept playback shortcuts while HandySync has focus.

- [x] Retain compact location across mode switches; persist coordinates through existing settings and restore after restart.
- [x] Clamp restored compact bounds to an available monitor; keep normal startup mode.
- [x] Accept Space for play/pause in both views, including when an action button has focus; suppress held-Space repeats.
- [x] Accept Left/Right (-/+5 seconds) and Up/Down (+60/-60 seconds) through the shared controller.
- [x] Preserve text-field typing/navigation and focused slider arrow adjustment.
- [x] Verify position/settings restoration and recovery from off-screen coordinates, shortcuts against simulated mpv, repeat suppression, and existing mode/device behavior (19 focused tests passed).
- [x] Run the complete solution build and tests after these changes (427 passed, 0 failed/skipped; build: 0 warnings/errors).

## Follow-up: compact tooltips

- [x] Add MinimalForm-only tooltips to both sliders and all three state buttons, including current values/states and action availability.
- [x] Provide state summaries on compact background panels for disabled-control hover areas; dispose the tooltip with the view.
- [x] Verify live values, state transitions, unavailable/closing hints, and compact-control coverage in the focused MinimalForm suite (15 passed).
- [x] Keep asynchronous tooltip refreshes on the UI thread; complete solution build and tests pass (428 passed, 0 failed/skipped; 0 build warnings/errors).

## PR review: queued seek playback eligibility

- [x] Recheck paused state and confirmed 1x speed after the controller's seek-resync command acquires the device gate, matching MainForm's existing guard.
- [x] Reproduce queued pause, 0.5x, 2x, and unknown-speed races with direct controller tests; verify each skips HSSP play and success logging and releases the gate.
- [x] Preserve successful seek resync when playback remains unpaused at 1x; focused controller/session-replacement selection passes 23 tests.
- [x] Run the complete solution build and tests after the review fix (433 passed, 0 failed/skipped; 0 build warnings/errors).

## PR review: queued synchronization playback eligibility

- [x] Recheck paused state and confirmed 1x speed after a synchronization tick acquires the device gate, matching MainForm's existing behavior.
- [x] Extend the direct-controller gate-race matrix to both seek and sync: paused, 0.5x, 2x, unknown speed, and unchanged playing/1x (10 cases); focused boundary/session-replacement selection passes 28 tests.
- [x] Run the complete solution build and tests after the synchronization fix (438 passed, 0 failed/skipped; 0 build warnings/errors).

## PR review: detach script readiness

- [x] Restore readiness after detach only when the current client also owns the installed script and its installed version matches the selected script version.
- [x] Reproduce failed upload/setup, stale installed version, and wrong installed client; verify no ready status or subsequent HSSP play. Preserve readiness/playback after successful restoration.
- [x] Run the focused controller, script ordering, and minimal-view tests (47 passed).
- [x] Run the complete solution build and tests after the readiness fix (443 passed, 0 failed/skipped; 0 build warnings/errors).

## PR review: range-slider Space input

- [x] Exclude Space on focused range sliders before shortcut handling of both key-down and character messages.
- [x] Verify both main and compact views retain thumb switching and subsequent upper-endpoint keyboard adjustment; preserve button-focused playback shortcuts.
- [x] Document Space thumb selection in the compact stroke tooltip and architecture; focused MinimalForm/DeviceSliderControl suite passes 34 tests.

## PR review: polling recovery deferred by slider adjustment

- [x] Separate consecutive polling failure counts from pending offset/stroke display recovery.
- [x] Keep recovery pending while adoption is blocked; clear it after applied/adopted values, confirmed writes, or a client change.
- [x] Reproduce unchanged-success recovery for offset/stroke drags in the poll host and another attached view, including an intervening failure after a successful read resets the counter (4 cases).
- [x] Run the polling suite (53 passed).
- [x] Run the complete solution build and tests after the polling recovery fix (449 passed, 0 failed/skipped; 0 build warnings/errors).

## PR review: normal geometry behind maximized/minimized state

- [x] Capture MainForm `RestoreBounds` in non-normal states and `Bounds` in normal state before entering minimal mode.
- [x] Verify repeated maximized/minimized round trips retain the original normal size/location when restored, alongside the prior window state (19 focused MinimalForm tests passed).
- [x] Run the complete solution build and tests after the bounds fix (451 passed on full rerun; 0 build warnings/errors). An initial integration-test timeout is recorded in verification.

## PR review: one playback command ordering implementation

- [x] Route connection and script-replacement resumes through the controller's pause handler and shared command generation.
- [x] Migrate playback/timeout/rate/session-replacement/shutdown tests from private MainForm handlers to controller commands without weakening their assertions.
- [x] Remove superseded form attach/detach, play/pause, position/rate/sync, transport, failure, and generation/timing handlers plus obsolete playback callbacks/fallback delegates and form transport flags.
- [x] Preserve timeout/caller-cancellation reporting, silent lifecycle cancellation, rate-stop failure guidance, and identity-guarded queued UI observations.
- [x] Add connection and script-replacement regressions: an older failed resume cannot suppress a newer controller synchronization command or clear readiness/sync.
- [x] Complete solution build and tests pass (453 passed, 0 failed/skipped; 0 build warnings/errors).
