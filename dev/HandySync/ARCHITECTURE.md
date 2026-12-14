# HandySync Architecture

## Responsibilities

HandySync follows an external mpv player and controls the Handy using REST API v3/HSSP. mpv attachment and device connection are independent: waveform/playhead tracking works without a device, and a Handy can join an existing session.

- `HandySyncSessionController` owns mpv attachment/detachment, playback/seek/rate observations, play/pause and relative-seek commands, synchronization, and the single playback-command generation/failure policy, alongside shared session resources and device operations. It owns selected script/path/revision, readiness, observed attachment, connection preparation/admission, status and accepted slider values. A single immutable view-state projection derives command availability from these facts, without inspecting controls.
- `MainForm` owns script parsing/selection input and connection/script workflow orchestration, dialogs/settings, and presentation. It commits successful selection to the session; readiness callbacks delegate to session state. Resume after script replacement or connection calls the controller's playback handler. It has no separate playback-command counter or duplicate mpv lifecycle/play-pause/synchronization implementation. The waveform's absolute-seek adapter and stop/restore host callbacks remain in the form.
- `MinimalForm` renders the same session and issues the same commands; view callbacks marshal to the UI thread and reject queued updates for replaced mpv sessions.
- `HandyApiClient` owns device/hosting HTTP clients.
- `ScriptWaveformControl` renders actions and raises video seek requests.
- Common supplies script parsing/CSV, mpv IPC, and logging.

Both forms render command availability and slider values from HandySyncSessionViewState. The session tracks connecting/prepared/disconnecting separately from installed-script readiness; readiness requires the current Handy client and selected revision to match installation. Client replacement clears preparation/readiness. Pending teardown disables edits in both views, then completed disconnect restores offline editing. This corrects the former full/compact availability discrepancy without sending offline values to the device. No separate HandyConnectionState publisher remains.

Further #86 work includes serialized session dispatch, ordered snapshot delivery, adjustment input registration, semantic value-health publication, and removal of remaining workflow/persistence host callbacks. Poll value adoption and command values commit before presentation; labels, temperature formatting and settings updates still use host callbacks. This state projection step does not complete session extraction.

## Movement-Speed Coloring {#movement-speed-coloring}

`ScriptWaveformControl` colors the existing full-duration action overview using Common's shared segment measurement, Fit/Manual range, square-root mapping, and Jet-style RGB palette. HandySync owns its own matching speed-color fields in its settings JSON; values are not shared with the editor. High-contrast drawing remains UI-specific and uses system colors with contrasting outlines.

The waveform retains its existing per-column position min/max envelope. For speed color, each pixel column receives the maximum valid average speed of any adjacent action segment whose time interval overlaps that column. Invalid-timing segments contribute no color; a column with no valid speed keeps the base waveform color. This maximum summary preserves fast movement in a compressed overview but hides slower overlapping segments and does not show individual segment values. The view still spans the whole available movie/script duration and does not zoom or scroll; use the editor for segment-level numerical inspection. The displayed colors describe script-space average speed at 1x, not physical device speed.

## Setup and Synchronization

Connection checks connectivity, selects HSSP mode, samples client/server clock offset, and installs the latest selected script. Scripts are hosted as CSV before setup. Empty scripts are rejected; failed replacements retain the previous valid script/path.

Version-aware installation captures client/script snapshots, serializes setup, and rechecks selection after upload. Synchronization stays suspended until the current version is installed. mpv position is tracked even without device readiness. Play/pause/seeks issue HSSP commands and periodic synctime corrects drift. `DeviceTimeMs` uses the mpv position only; HSTP offset is device-side and applies immediately during HSSP playback. Clock sampling currently happens during device connection, not periodically.

The main form exposes an offset slider and a two-thumb stroke-range slider. On connect, device-control support is gated by firmware, slider capability is read, and current offset/stroke values are adopted into the controls/settings without writing them back. User changes are debounced and sent through the device-command gate. Offset/stroke are polled every five seconds and refreshed on form activation; external changes update the controls unless a local edit or write owns that value. Motor temperature is read every third poll tick. Device-control writes are independent of mpv playback state.

Device playback requires an observed mpv speed of exactly 1x. Unknown or non-1x rates stop the device and show a warning, including when another application changes the shared player's speed. Seek, periodic sync, and offset commands are suppressed and queued commands recheck the rate after acquiring the device gate. Restoring confirmed 1x resumes from the current mpv position if playing; paused video leaves the device stopped. Stop failures are shown explicitly and cannot guarantee that physical motion has ceased. HandySync never writes the player's speed. Non-1x hardware rate compensation remains unsupported.

## Ordering and Lifecycle

All playback producers, including post-connection and post-script-replacement resumes, share the controller's command generation. A late failed resume cannot clear readiness or stop synchronization after a newer controller command has queued. Failure handling preserves distinct timeout/caller-cancellation diagnostics, silent lifecycle cancellation, rate-stop failure guidance, and stale-client/session rejection. MainForm's superseded attach/detach, pause/position/rate/sync, transport, failure, and timing/generation implementations and the controller's playback fallback delegates have been removed. UI hosts retain the callbacks needed to obtain inputs, stop/restore the selected script, and render view state; further form/session boundary cleanup remains tracked in #86.

- One device-command semaphore covers connection requests, setup, playback, clock sync, and final stops.
- Every Handy REST/hosting request and response read has an explicit budget (10 s for status/control, 5 s per server-time sample, 60 s for upload) enforced through linked cancellation and an independent task wait. A timeout surfaces as a failed operation with safe operation text, distinct from caller cancellation, and never triggers dependent setup/play steps. If transport or body reads ignore cancellation, the request wait still ends, but cancellation sources, HTTP clients, and the device-command gate remain retained until the underlying task settles. Late failures are observed and late success cannot replace the reported timeout/cancellation.
- Queued work rechecks client/session identity after acquiring it. Playback notifications retain their originating session, including queued waveform/duration updates. Seek, play/stop, and synctime failures are handled only if their captured mpv session and Handy client are still current; a late timeout from a replaced target neither clears readiness, stops sync, nor logs/reports against the new target.
- A session-transition semaphore serializes start/stop. Start remains disabled until teardown and readiness restoration finish.
- Close waits at most 2 s for an in-progress mpv attach/detach transition, then proceeds. Once shutdown starts (the lifetime token is canceled), an outstanding transition skips any remaining UI, status, script-reinstall and device work: a detach that is queued for the command gate is canceled, and the final Handy stop belongs to the shutdown teardown. The transition only releases its mpv session and the gate, so it cannot touch the form after `Close()`. Status updates and mpv-disconnect callbacks are ignored once the form is closing or disposed.
- Disconnect suspends command admission, cancels pending debounced writes and in-flight requests for the captured client, and waits at most 60 s for the command gate. The stop request uses the 10 s control cancellation budget, while the caller waits at most 2 s for its task. If stop is still pending, disconnect remains pending and a deferred observer retains the client and command gate until that task completes; only then does it dispose the client and re-enable reconnect. If the command gate does not drain, disconnect/close proceeds at the 60 s deadline while retaining the captured client; a background continuation waits for the gate, attempts stop, and disposes only after in-flight work completes. Stop failure or timeout is logged safely and never reported as a confirmed stop. Repeated disconnect requests share the in-progress teardown.
- Timed-out or canceled request work cannot return success even if its transport ignores cancellation and later completes; the operation checks its linked token after the hard wait. Disconnect stop teardown also waits for underlying transport completion, not merely the bounded request task, before disposing or releasing the gate. A transport that never settles leaves teardown/reconnect pending; forcibly disposing it or admitting overlapping commands is not supported. Closing completes after best-effort cleanup without a shutdown error dialog. Normal session stop keeps the device connection and installs any selection changed during stop before restoring readiness.

These are implemented foundations, not a complete recovery state machine or coalescing queue. Retries, recovery, duplicate suppression, and expanded diagnostics remain tracked in [GitHub Issues](https://github.com/JamesCase2563/ScriptSyncPilot/issues).

## Window Position and Playback Shortcuts

MainForm mode snapshots store its normal geometry separately from window state: `Bounds` when normal, `RestoreBounds` when maximized/minimized. Leaving minimal mode preserves the normal size/location for subsequent unmaximize/restore operations.

MinimalForm owns a disposable tooltip component for its sliders, state buttons, and background summaries. Tooltips follow published slider values, connection/playback states, and command availability. They show values without adding permanent numeric labels to the compact layout. This compact help does not add tooltips to MainForm.

MinimalForm retains its location across mode switches and persists `MinimalWindowX`/`MinimalWindowY` through the existing application settings-save workflow. Saved coordinates are optional for older settings files; entry clamps the compact window to an available screen's working area. Application startup remains in normal mode.

`HandyPlaybackShortcuts` translates focused-window keyboard input in both views into controller commands: Space toggles play/pause, Left/Right seek -/+5 seconds, and Up/Down seek +60/-60 seconds. It consumes Space over action buttons so it does not activate the focused connection/attachment button and ignores held-Space repeats. Text fields and slider arrows retain their input; on a focused range slider, both Space key-down and character messages remain available for selecting the other thumb. The controller owns the playback toggle and relative-seek operations; no additional session or global keyboard hook is created.

## Drag-and-Drop Script Opening

MainForm and its owned MinimalForm accept one existing `.funscript` or `.json` file dropped on their surfaces or child controls. `FunscriptFileDrop` handles file-drop presentation and forwards the path to the existing MainForm script-load workflow. It does not create a session or implement a second script-loading path. Drops preserve the active window mode; a ready device uses the existing replacement-script setup workflow. Invalid contents preserve the previously loaded script. Unsupported extensions, multiple files, missing files, non-file data, and drops while closing are rejected.

## Settings and Connection Keys

HandySync owns its device-specific settings and credential protection; these do not belong in Common. Settings live in `%APPDATA%\ScriptSyncPilot.HandySync\settings.json`. `AppSettings` saves an ordered `ConnectionKeys` array of versioned entries containing stable IDs, labels, and Base64-encoded Windows DPAPI `CurrentUser` ciphertext. The form uses the first key; edits update that entry without duplicating it.

Internal settings operations add a labeled key and return its ID, retrieve/decrypt the first key (null when none), and delete by ID. Deleting the first promotes the next; deleting the last clears the runtime key and persists an empty collection on save. Surviving IDs, labels, and order are preserved. Failed protection/promotion leaves state unchanged; invalid/unknown deletion IDs are reported explicitly. Operations affect in-memory settings until `Save` is called. Key-management UI remains deferred.

The form explicitly retrieves the first saved key at initialization. Connection uses the editable textbox's trimmed value, allowing re-entry or intentional changes; it does not silently revert edits to the stored value. An internal settings/client-factory constructor enables form-level request-header tests without a device or real network; the public constructor retains normal settings loading and client creation.

Legacy plaintext `ConnectionKey` values are ignored, not migrated; users are prompted to re-enter their key. Other settings retain their semantics. All saved entries must decrypt successfully before settings become usable. Load errors are reported and abort startup without overwriting the file; save errors are shown and prevent closing while allowing retry.

Save protects/serializes before file I/O, writes a unique create-new staging file in the settings directory, flushes it to disk, and atomically replaces the existing file (or moves it into place on first save). There is no truncate-in-place fallback. Candidate protected entries are committed in memory only after successful replacement. Handled failures clean up owned staging files; cleanup failures are logged without sensitive details. A crash before replacement may leave a protected temporary file. Filesystem/hardware durability and manual power-loss recovery are not guaranteed by the automated tests.

DPAPI protection is tied to the Windows account/profile; copying the settings file to another account/machine is not supported migration. It does not protect against same-user malware/processes, administrators, or an unlocked session. Runtime keys remain in managed memory and the input control.

## Diagnostics and Temporary Script URLs

Temporary hosting URLs are bearer capabilities. Upload completion logs only a status message; the returned URL is passed to HSSP setup but not shown in either log surface or saved in settings. Upload/setup and shared playback/sync HTTP diagnostics retain operation names, numeric HTTP statuses, and numeric device error codes, not response bodies, HTTP reason phrases, device error names/descriptions, or raw transport exception details. Unsafe inner exceptions are not retained. Parsed device errors no longer populate `HandyApiException.Name`.

Transport/read cancellation stays a cancellation exception with safe operation text. Malformed upload or nonempty PUT responses fail explicitly rather than becoming success-shaped defaults; empty successful PUT responses remain accepted. Existing historical logs are not rewritten or rotated by this feature.

## Requirements to Preserve

Polling request-failure streaks and pending display-state recovery are separate controller state. Successful reads reset consecutive failure counts even during slider adjustment; recovery from an unknown display waits until adoption is permitted in all views. An eligible unchanged read restores applied, and successful adoption/writes or client replacement clear the relevant recovery state.

Retain command ordering and stop-before-dispose during service extraction. Recovery follows current mpv position without resetting video. Device controls require firmware 4+ with `fw_status` other than update-required; stroke controls are disabled when capabilities report no slider. This control-specific gate does not reject the separate HSSP connection/setup. Firmware updates are not a ScriptSyncPilot feature; users are referred to official manufacturer instructions. Never log connection/authentication credentials.
