# Complete HandySync session extraction

Status: accepted design; M2 complete and M3.1 canonical load command implemented; remaining script/workflow extraction is pending. Updated: 2026-12-15.

Issue: [#86](https://github.com/JamesCase2563/ScriptSyncPilot/issues/86), under [HandySync GUI improvements #57](https://github.com/JamesCase2563/ScriptSyncPilot/issues/57).

Implementation sequence and task status belong in [PLAN.md](PLAN.md). Baseline callers and test dependencies are recorded in [INVENTORY.md](INVENTORY.md). This design follows the [UI/application boundaries](../../README.md#ui-and-application-logic-boundaries) and preserves the contracts in the [current architecture](../../HandySync/ARCHITECTURE.md).

## Goal and scope

Make the session layer the authority for HandySync application state and workflows. MainForm and MinimalForm should render the same state and translate input into the same commands. Hiding either form must not change session behavior or prevent state updates.

This is an ownership refactoring. Preserve current connection, script replacement, playback, device controls, persistence, and window behavior. GUI rearrangement, new recovery/retry behavior, editor extraction, additional backends, and a new Common/controller project are outside scope.

## Current baseline

The controller already owns mpv attachment/detachment, playback events, play/pause and relative seek, synchronization, the playback-command generation, device operations, timers, cancellation, gates, and bounded/deferred teardown. The old MainForm playback implementations and separate generation counter have already been removed. They are not work to repeat.

The remaining boundary problems are:

| Current production path | Remaining responsibility to extract |
| --- | --- |
| MainForm.LoadScript / ReSetupScriptAsync | Selected script/path, revision, parsing outcome, replacement/setup and resume orchestration |
| MainForm.ConnectHandyAsync | Connection orchestration, readiness, failure/disconnect decisions |
| MainForm.PublishSessionState | State assembled from form fields, enabled controls, slider values, and status text |
| IHandyPlaybackHost implementation | Readiness, stop/restore operations, time helpers, mpv callback forwarding, absolute seek |
| Connection, polling, disconnect and session host callbacks | Application state updates mixed with control rendering and settings mutation |
| MainForm closing handler | Settings collection, save/retry decisions, shutdown admission, and resource orchestration mixed with window closing |
| Controller connection delegates | Commands route back into MainForm to perform the workflow |

Several controller operations currently update accepted values through UI callbacks. State must instead commit before any notification to a view. Merely moving existing host implementations into another class would leave these ownership problems unresolved.

## Target ownership

Keep these components in ScriptSyncPilot.HandySync. Names below describe proposed boundaries; avoid adding abstractions that do not remove a production dependency or make a meaningful test possible.

| Component | Owns |
| --- | --- |
| HandySyncSessionController | Public application commands; canonical session state; command admission; playback coordination; existing client/session identities, gates, timers, cancellation and teardown |
| Focused script workflow | File parsing/validation and selection/replacement orchestration, using controller-owned installation operations |
| Focused connection workflow | Connection preparation and failure/resume orchestration, using controller-owned device operations |
| Settings persistence adapter | Building/saving a settings candidate from session values and explicit UI preferences; existing load-error and save-failure policy |
| MainForm / MinimalForm | Layout, dialogs, input translation, rendering, UI dispatch, window transitions, geometry, hover opacity and tooltips |
| Composition root | Constructing one session and its dependencies, wiring views, and arranging final disposal |

The controller remains the single owner of clients, gates, timers and teardown. Workflow collaborators do not create parallel resources or dispose resources they borrow. Split orchestration into focused collaborators as it moves; do not replace a large form with an equally entangled controller.

```mermaid
flowchart TD
    Main[MainForm] -->|commands and explicit inputs| Session[Session controller]
    Minimal[MinimalForm] -->|same commands| Session
    Session --> Script[Script workflow]
    Session --> Connection[Connection workflow]
    Session --> Settings[Settings persistence]
    Session --> Resources[Existing mpv / Handy operations and resource lifetime]
    Session -->|immutable snapshots and log notifications| Main
    Session -->|same snapshots and log notifications| Minimal
```

## Commands and state

Expose explicit commands for loading a script, connecting/disconnecting, attaching/detaching, play/pause, absolute and relative seek, offset/stroke changes, refresh, and application close. Reuse existing controller commands where they already provide the behavior. Buttons, shortcuts, startup loading, waveform seeking, and file drops must converge on these commands.

Connection key and pipe name are explicit inputs captured when admitting a command. Workers must not read textboxes. Retain the existing rule that connection uses the current edited key, including an intentionally blank value. Keep credentials out of published state and diagnostics.

Keep selected script/path/revision, device connection phase, attachment, readiness, playback observations, accepted control values, capabilities, value health, temperature, and status in session-owned state. Connection and attachment are independent. Connected does not imply that the selected script is installed or that playback is eligible.

Readiness requires the current client and selected script revision to match the installed client/revision, with setup and teardown constraints satisfied. Device playback additionally requires a current attached mpv session, an unpaused player, and confirmed speed exactly 1x. Revalidate these conditions after gate waits; a snapshot's command availability is never sufficient authorization for queued work.

Extend the immutable HandySyncSessionViewState rather than retaining independent form state. It should carry:

- Connection/attachment/playback state and explicit command availability.
- Selected script identity/path and a read-only waveform data snapshot, position and duration.
- Accepted offset/stroke values, capabilities, semantic value states such as applied/unknown, physical range, and temperature information.
- User-facing status and closing/pending teardown state.

Derive availability from session facts, never control Enabled properties. Use one projection for both views and reconcile or remove overlapping connection-state publication. Renderers choose layout, formatting, colors and tooltips from these facts. Rendering must not republish state, schedule writes, or mutate settings.

Treat the selected Funscript as session-owned. Prepare read-only waveform data once per successful selection, not once per playback tick; views must not receive a mutable script that can change installation state behind the controller.

## Dispatch and view lifetime

Implementation decision (2026-12-14): HandySyncSessionDispatcher serializes short synchronous projected-state commits on the calling thread. It delivers queued notifications in order on an injected application synchronization context. This keeps commits and deferred resource cleanup independent of UI message pumping. Program supplies the production WindowsFormsSynchronizationContext dispatcher; standalone form construction owns a fallback application dispatcher, and controller-only tests can use a context-free dispatcher or a controlled context. The dispatcher owns no form handle and performs no synchronous cross-thread UI send.

HandySyncSessionState assigns increasing revisions only when snapshot facts change. Each view registration tracks its last delivered revision and becomes inactive on detach/dispose; reattaching the same view creates a new registration. Both renderers also reject older revisions. Delivery is serialized with registration changes, and reentrant state changes queue their notifications behind the current delivery. Renderer callbacks stay synchronous and nonblocking; transport awaits remain outside short commits.

Queued waveform/view work uses the same application context with a captured registration, while mpv-disconnect work uses a session callback with a captured session identity. Disconnect completion commits status, admission and cleared failure state to the same snapshot channel; the former separate completion-presentation callback has been removed. Stopping delivery invalidates queued callbacks while leaving short commits usable for retained-resource cleanup. Remaining workflow inputs, stop/restore and waveform callbacks and logging retain their existing boundaries until their later tasks are implemented.

Value publication decision (2026-12-14): the session also owns typed offset/stroke health, accepted device preferences, physical stroke measurements, a copied immutable slider-settings record, and temperature availability/band/value. Accepted numbers and health commit together before observers or diagnostic reporting. Rendering performs formatting only. Connection/playback status setters, readiness setters and value-setting callbacks were removed from host contracts; connection state uses only the session projection. Polling retains separate failure streaks and pending health recovery, and a successful unchanged read during adjustment cannot clear pending recovery. Read/write commits revalidate their captured client and write ownership where applicable; a new local write cannot be confirmed by a superseded response.

Use an explicit session dispatch dependency to serialize state changes and notification ordering. Its production implementation can use the application UI synchronization context; it must not depend on MainForm.BeginInvoke, a particular form handle, or window visibility. Tests supply a controllable dispatcher. This does not require replacing the existing WinForms timers or making the application platform independent.

After asynchronous work, return to the session dispatcher to validate captured identities/revisions and commit state. Publish a snapshot only after the commit. Give snapshots a monotonically increasing revision so queued rendering cannot replace newer state. Views marshal delivery as necessary and ignore delivery after their registration has ended.

Do not hold a state lock while awaiting device or mpv work. Keep transport work asynchronous. Resource retention and deferred cleanup must continue even if all views are detached or the application message loop has ended; cleanup must not await a view notification.

Each view registration reports offset/stroke adjustment activity through explicit input notifications. Suppress polling adoption while any visible registered view is adjusting that value. End adjustment on release, capture loss, hiding or unregistering the view so stale interaction flags cannot block adoption indefinitely. This replaces polling view/control getters without moving drag geometry into the session.

Implemented interaction boundary (2026-12-14): AttachView returns an IHandySyncViewRegistration token with SetAdjusting, SetVisible and Dispose operations. Input changes and adoption decisions share the session dispatcher. Tokens store separate offset/stroke flags; hidden tokens clear both and ignore begin notifications, and showing them does not restore old activity. Detach/disposal clears activity and invalidates the token, so stale events cannot affect a new registration for the same view.

HandySyncSliderInputs is the shared view adapter. It translates DeviceSliderControl.AdjustmentChanged events and owner visibility/disposal into token notifications, cancels local capture on hide/dispose and removes its subscriptions when disposed. The control reports begin before numeric changes, emits end once on release/capture loss, and also cancels on disabling, hiding, handle destruction and disposal. Hidden controls ignore queued mouse-down input; failed capture does not leave an active adjustment. Programmatic rendering remains silent. Keyboard/accessibility value edits continue to use the existing edit-version/debounced-write rules rather than creating a persistent drag.

## Script and connection workflows

### Script selection and replacement

M3.1 implementation history (2026-12-15): HandySyncSessionController.LoadScript is the canonical load command. It performs synchronous file parsing/empty-action validation outside the dispatch commit, checks lifecycle admission before reading and before selection, and commits selection/path/revision through the existing session operation. A rejected load preserves the current selection and reports the existing fixed safe diagnostic. Success returns HandySyncScriptLoadResult with the accepted script/path/version and whether the previous device state required setup; success reporting follows the selection commit.

Startup (for an existing saved path), a chosen Browse path and drops on either form reach this command through the existing MainForm.LoadScript adapter. That adapter renders the accepted path/waveform and invokes the existing ReSetupScriptAsync continuation when required. It contains no file parsing/validation or selection mutation. The result's script reference is for that existing read-only renderer; publishing independent read-only waveform data is M3.3. Moving the replacement continuation into a focused workflow and removing the adapter are still pending, so M3.1 does not complete M3.

1. Parse and validate the candidate file without mutating the active selection. Reject empty actions and preserve the current script/path on invalid input.
2. Commit a successful selection and increment its revision together. If parsing becomes asynchronous, reject an older load completion after a newer selection request.
3. If connected, clear readiness before scheduling installation. Reuse the version-aware upload/setup loop and the existing device gate. Never install or resume from a stale captured script/client.
4. Restore readiness only when the installed client/revision matches the current selection. Resume through the existing controller playback handler and its generation policy.
5. Preserve existing safe failure reporting and disconnect behavior when device replacement setup fails. Distinguish this from a file validation failure, which retains the previous selection.

Do not roll back a successfully selected new script merely to make the old installed script appear ready. A failed install must not enable playback of the wrong script.

### Connection and disconnection

Move the complete MainForm connection orchestration into the session workflow: input validation, command admission, client creation, connectivity/firmware checks, HSSP mode, clock sampling, capability/value reads, script installation, readiness, and optional resume. Reuse existing implementations for these operations rather than creating a second connection path.

Preserve the distinction between device-control capabilities and HSSP eligibility. Adopt values read on connection without writing them back. Guard every continuation against replacement, disconnect and close. Resume after connection uses the same playback generation as every other producer.

Disconnect continues to suspend admission, cancel pending writes/in-flight work, drain the gate, stop, and retain resources until pending transport settles. Publish pending/completed state from the session instead of calling CompleteDisconnectUiState to establish application facts. Reconnect stays unavailable while deferred teardown owns the previous client.

## Playback, polling and ordering

Move the remaining absolute-seek adapter, device-stop/script-restore callbacks, readiness access and time calculations into session code. Wire mpv duration/disconnection callbacks directly to session-owned handlers. Remove IHandyPlaybackHost when its last non-presentation responsibility has migrated; do not reintroduce removed fallback implementations.

Preserve the existing session-transition and device-command gates and their acquisition order. Installation, normal detach restoration, and shutdown must not reacquire a gate already held by their caller. Document acquisition boundaries while migrating each operation. Workflow collaborators invoke controller operations rather than owning their own gates.

Retain these regression-sensitive contracts:

- Playback, seek and synchronization recheck identity, pause and confirmed 1x speed after waiting for the device gate.
- Late failures cannot clear readiness or suppress a newer playback command.
- Normal detach restores readiness only for the installed current client/script revision.
- Debounced offset/stroke writes retain latest-value ordering and are cancelled during disconnect/close.
- Poll failure counts and pending display recovery remain separate. An unchanged successful read during adjustment must not lose the pending recovery; adopt/recover only when permitted.
- Accepted values and value-health transitions commit in session state even when a view is hidden. View rendering must not cause write-back loops.
- Keep timeout, caller cancellation and lifecycle cancellation behavior distinct, including safe logging and stop-failure guidance.

Characterize existing disconnected slider-edit behavior before replacing Enabled-derived availability. Preserve it explicitly rather than accidentally disabling offline value editing.

## Settings and shutdown

Forms supply an explicit preferences snapshot for UI-owned values such as window positions and waveform color choices. Session values supply selected path and accepted device values. Editable connection/pipe inputs are passed explicitly. A persistence adapter prepares/saves settings without inspecting controls; preserve the current settings format and credential protection.

Keep window-close mechanics in MainForm, but move close admission, save/retry policy and shutdown orchestration behind one session close command:

1. Reserve the close attempt and publish closing availability without cancelling the session lifetime yet. Reject duplicate close attempts.
2. Save the combined settings candidate using the existing save policy. When startup used fallback settings after a load error, preserve the existing protection against overwriting the unreadable file.
3. If saving fails, return an explicit result for the form's error dialog, restore command admission, and permit retry. Do not stop timers, cancel the lifetime, disconnect, or dispose on this path.
4. After save succeeds or the existing skip-save policy applies, invoke the existing idempotent bounded shutdown. Keep stop-before-dispose and deferred resource retention intact.
5. Return the close result so MainForm can permit its final Close. MinimalForm X still returns to MainForm and never invokes application shutdown.

Composition arranges one final disposal path. Repeated close/dispose calls may be idempotent, but must not create independent owners of the same timers, clients or cancellation sources. Use the existing injectable settings/client factories during migration; do not break testability to move construction into Program.

## Validation and completion boundary

Controller/service tests should construct a session without MainForm and control transport completion, dispatch and ticks where needed. Preserve existing ordering/timeout tests and migrate assertions to session facts rather than private form fields. Add tests for extracted decisions, not wrappers that only forward a call.

Keep a smaller form integration suite for wiring, rendering without feedback, shortcuts/range-slider Space, file drops, mode transitions, geometry, tooltip state, and close/save-failure presentation. Existing behavior, including 30% resting/70% hover opacity and compact X returning to full mode, remains unchanged.

The final ownership audit must find no application workflows behind form host callbacks, no session facts derived from controls, no duplicate resource owner, and no legacy path kept solely for old tests. Update permanent architecture only once the new production paths exist. Record actual build/test results and manual hardware/mpv limitations in VERIFICATION.md during implementation.


### M3.3 implementation — read-only waveform publication (2026-12-15)

The M3.1 adapter described above has now been removed. Startup/Browse/drop inputs call the same session command; rendering follows the ordinary session snapshot channel. HandySyncScriptWorkflow prepares HandySyncWaveformData outside the dispatch commit, copies value-type actions into an array-backed read-only collection, and precomputes duration/fitted speed range. Selection commits the prepared payload together with path/revision and readiness invalidation. Later state projections and view attachment reuse that same payload; a newly accepted revision receives a new payload, and invalid/obsolete loads leave the selected payload intact. The load receipt no longer exposes Funscript.

MainForm renders the path and snapshot after its existing revision guard, and supplies snapshot values to the speed-color preferences dialog. ScriptWaveformControl retains drawing, width-dependent min/max and speed aggregation, colors, media-duration axis, playhead and seeking. SetWaveform ignores the same payload instance, so ordinary session updates cannot reset the playhead or refit the script. Playback observation callbacks remain unchanged for their later migration.


### M3.4 implementation — installation/readiness/resume safety (2026-12-15)

Setup success is recorded only after cancellation is rechecked, and the installation-record commit rechecks client identity, lifecycle admission and cancellation. A successful older setup may still be recorded at its actual version; the loop then stops/replaces it, while the readiness predicate rejects the version mismatch. Failed/canceled setup does not establish installation for the selected revision.

CompleteDevicePreparation accepts the expected client and commits preparation/readiness/status together. Stale client completion has no effect; an installed-version mismatch leaves the device connected with readiness false and status "Handy connected; script not ready". MainForm checks the result before proceeding. Connection and replacement resume both call ResumeAfterScriptSetupAsync with the client/version whose setup completed. The shared playback handler checks that identity/version on admission, after acquiring the device gate and after transport completion, while retaining pause/rate rechecks and the existing command generation. Seek/synchronization observations retain the selected revision across their gate waits too. Failure admission checks captured session/client/version and shared generation inside the dispatch commit before clearing readiness, so an older failed command cannot invalidate newer work.

The session still owns one gate, one set of clients/timers and one playback generation. Connection orchestration and playback stop/restore host callbacks retain their existing ownership until M4/M5; this task hardens their installation and resume boundaries without moving those remaining workflows.


### M3.5 implementation — remove the restoration host dependency (2026-12-15)

Detach calls EnsureCurrentScriptInstalledAsync directly on its owning session. IHandyPlaybackHost.RestorePlaybackScriptAsync, the MainForm implementation and test fake restoration delegates are removed. Together with the M3.2/M3.3 removals, no script selection/version or restoration input comes from a form host. MainForm.LoadScript/ReSetupScriptAsync remain absent; startup, Browse and both drop surfaces still use the session load command.

The final detach readiness/status update is one state commit guarded by the captured client identity. If a new client becomes current during the retained installation, the old restoration cannot replace its readiness or status. Success for the original client still requires its installed version to match the selected revision; failure retains the existing diagnostic and not-ready policy. The stop-device callback and playback observation/presentation callbacks remain at their earlier boundary until their subsequent workflow tasks.


### M4.1 implementation — explicit current connection inputs (2026-12-16)

MainForm and MinimalForm gather the current key/pipe strings as UI input translation and pass them to ConnectHandyAsync(connectionKey) / AttachMpvAsync(mpvPipe). MainForm exposes UI-only ConnectionKeyInput/MpvPipeInput accessors for compact-view action handlers; the session and workflow delegates do not call those accessors. ConnectHandyAsync passes its captured, trimmed key through the temporary Func<string, Task<bool>> workflow delegate and MainForm.ConnectHandyAsync(key) into TryCreateHandyClient(host, key, out client). AttachMpvAsync carries its normalized pipe argument across the session-transition gate wait into MpvSession.AttachAsync. No parameterless fallback commands or host key/pipe getters remain.

Blank key rejection uses the existing fixed key-required log/status; blank pipe rejection uses the existing fixed actionable attach-failure log/status before creating a session or waiting for the gate. Neither command substitutes saved settings for blank/current inputs. Neither input is added to published snapshots or diagnostics. Existing lifecycle admission, script requirement, single client factory, transition/device gates and resource ownership remain in place. Connection orchestration, client creation/settings/lifecycle hosts and disconnect workflow delegates remain until M4.2 onward.


### M4.2 implementation — focused connection workflow (2026-12-16)

HandySyncConnectionWorkflow now sequences the complete connection path: safe connecting status, explicit-key client creation, existing connectivity/firmware/mode/clock/control preparation, latest-script completion and version-bound playback resume. Firmware rejection and expected errors select the retained completion status and invoke the session's existing teardown. The coordinator preserves stale-client/lifecycle rejection and rechecks identity after diagnostic reporting before cleanup. It returns the physical connection result; playback readiness/failure remains governed by the shared session playback policy.

The controller constructor receives one Func<string, HandyApiClient> factory in place of the connect/disconnect workflow delegates. MainForm passes that composition dependency directly and no longer stores a second factory field, implements IHandyConnectionHost, or defines ConnectHandyAsync/DisconnectHandyAsync workflow methods. Internal session connection services provide the old low-level operation interfaces from session lifecycle/settings/logging; no preparation decision or state adoption calls back into a form. Direct disconnect and script-replacement failure use the same session-owned drain/stop/disposal path and injected drain timeout.

The existing connection/device operations, clock sampling, script workflow, gates, timers and pending-request retention remain in the controller. The low-level IHandyConnectionHost and test fakes remain for subsequent contract auditing; playback timing/observation and settings/close presentation hosts remain for M5/M6. No second client owner, retry framework or resource lifetime was introduced.


### M4.3 verification - operation and resource reuse (2026-12-16)

The M4.2 production path already reuses PrepareDeviceAsync, ReadAndAdoptDeviceControlsAsync, EstimateClockOffsetAsync and the focused script workflow's installation/cache. No production change was necessary. Five additional connection-workflow cases now verify exact request order and 15 samples, known clock-result adoption, slider/no-slider/capability-failure adoption without writes, no HTTP work for cached installation/completion, and use of the session's device gate for every device/hosting request. Replacement and reconnect keep the same gate/timer objects and factory dependency; only a new admitted connection requests a new client. The detailed call/ownership audit and actual results are recorded in VERIFICATION.md.


### M4.4 implementation - authoritative readiness/disconnect publication (2026-12-16)

Readiness remains derived from session-owned preparation and installed-client/selected-version facts. Disconnect admission now publishes a coherent disconnecting status with readiness/preparation invalidated. The view state adds IsDisconnectPending for retained drain/stop/request work; it is set before pending diagnostics and cleared with final availability/status at completion. This uses the existing dispatcher and snapshot channel, without a form state-setting callback.

Retained disconnect failure status is no longer directly writable. The connection workflow uses a client/generation-guarded session command and rechecks identity after publication; a new client clears the old retained reason. Deferred cleanup is registered before invoking diagnostics, including hard request timeouts whose transport remains active. Normal finalization uses nested finally blocks so reporting/disposal diagnostics cannot skip gate release and completion publication. Reporting exceptions retain their existing propagation behavior rather than being silently swallowed. Shutdown/save admission callbacks remain at their earlier M6 boundary; they do not establish connection readiness or disconnect completion.


### M4.5 implementation - remove superseded connection contracts (2026-12-17)

The connection workflow now depends only on HandySyncSessionController. IHandyConnectionHost, ConnectionServices and the host-bearing low-level operation overloads are removed. Creation invokes the one injected factory directly; preparation, firmware/clock work, initial adoption and failure reporting use session lifecycle/state/logging without a host argument. The initial adoption operation no longer needs a polling host solely for logging. Actual polling/temperature diagnostic callbacks remain for their later task.

IHandySyncSessionHost now contains only Settings and Log. Unused lifecycle/token getters and dispatch forwarding are removed; the one waveform Post forwarding caller now invokes the same registered-view session dispatcher directly. IHandyShutdownHost keeps active pending/failure diagnostics while unused request/started members and the no-op completion callback are removed. Form save/close policy, active playback timing/stop/observation and disconnect reporting remain unchanged for M5/M6. Tests migrate to session dependencies and direct commands rather than retaining fake connection hosts or a deleted-form-method compatibility shim.


## M6.1 implemented settings-input boundary (2026-12-18)

HandySyncUiPreferences carries optional compact-window coordinates plus waveform coloring/scale/manual range choices. MainForm captures it explicitly at the persistence boundary, using current compact coordinates (also while hidden) or preserving saved coordinates if that view was never opened. Key and pipe inputs remain explicit separate strings; the preferences record and session snapshots contain no credentials/pipe values.

HandySyncSettingsPersistence takes one immutable accepted session snapshot and those explicit inputs. Prepare combines accepted path/offset/stroke values and UI preferences in the existing AppSettings model; Save invokes the original injectable writer. Reusing the model preserves its protector, ordered protected-key entries/IDs/labels, load/reentry metadata and the characterized in-memory values after a failed save. No serializer round trip, replacement settings object, new settings format or credential policy is introduced. Prepare does not write to disk; the existing form skip-save/load-error and error/retry/close policy remains for M6.2 onward.

MainForm no longer assigns settings fields in its close handler, compact LocationChanged event or color-dialog acceptance. The dialog and window retain UI presentation, and the close handler captures preferences and passes session facts to the adapter. Composition currently creates the adapter alongside the form's existing injected settings/writer; closing/save admission and final disposal remain the subsequent M6 tasks.


## M6.2 implemented close command (2026-12-18)

RequestCloseAsync accepts explicit preferences/key/pipe inputs and returns HandySyncCloseResult (ShouldClose, SettingsError, AlreadyRequested). The session owns its injected settings adapter and startup save permission. It reserves an active attempt and publishes closing availability before preparation/save, without canceling lifetime or stopping timers. Other close attempts during preparation/save/shutdown or rollback delivery are rejected without applying their inputs. SettingsException restores availability/status before returning the existing safe settings-error message; the attempt flag clears before the form receives that result, permitting retry with fresh inputs.

Success or the existing unreadable-startup skip policy enters the private idempotent shutdown engine. Transition/drain/stop budgets and deferred cleanup ownership are unchanged. Final close permission is read-only outside the session and becomes true after shutdown completes or faults; reporting failure cannot prevent the close result. MainForm retains input gathering, error presentation and the permitted final Close call. It has no save/admission/retry/shutdown policy or writable closing aliases. IHandyShutdownHost and the form's disconnect/shutdown reporting implementations are removed; remaining IHandyDisconnectHost callers belong to low-level teardown diagnostics/tests. Composition/disposal and the M6.3-M6.6 preservation/audit tasks remain explicit.


## M6.4 implemented composition and final disposal (2026-12-18)

HandySyncApplication is the common composition path for Program/default MainForm startup and injected MainForm construction. It owns loaded/fallback settings metadata, the settings adapter, one session and any dispatcher it creates. Explicitly supplied dispatchers remain borrowed; a dispatcher factory supports owned-dependency injection. Session construction is single-use and seeds accepted settings values before view registration. A private composition host supplies Settings/Log, so MainForm no longer implements an application workflow host. Existing injected settings/client/save/reporting/drain/dispatcher constructor calls retain their signature and route through this object.

Default dispatcher creation is lazy in CreateSession, after the form has initialized WinForms. Creating it earlier during constructor-argument evaluation can make it own a native marshaling context later reused by UI awaits; disposing that context while retained operations resume breaks deferred cleanup. The lazy boundary preserves the established context lifetime without requiring a MainForm handle. Startup load errors still create fallback settings with save permission disabled.

MainForm.Dispose is the sole production route to application disposal; FormClosed only resets window-mode presentation. Constructor failure calls the same Dispose path. Application disposal is idempotent, invalidates session delivery/cancels lifetime through Session.Dispose, then disposes only an owned dispatcher. View/registration/tooltip destruction follows notification invalidation. Session DisposeAfterOperationsAsync remains the only gate/client/player finalizer and retains transition-then-device/request drain ownership. Application.DisposalCompleted exposes that task; it does not block or pump the UI. Remaining contracts/helpers and comprehensive close-during-work coverage remain M6.5-M6.6 work.


## M6.5 implemented contract cleanup (2026-12-18)

All former form workflow host interfaces are removed. HandySyncApplication passes the existing settings object, logging delegate, client factory, dispatcher and settings adapter directly to the session. Disconnect's active diagnostic seam is an explicit Action<Exception>, preserving reporting-failure cleanup tests without an application host or forwarding object. Script/session logging uses the same injected sink; diagnostics establish no application facts.

The view contract now contains only immutable snapshot delivery; unused log broadcast and callback surfaces are gone. View cleanup uses the existing registration token, and form-owned manual snapshot publication/state aliases are removed. Shutdown retains its private idempotent Task but no unused result record. Firmware tests target the production typed read operation; the test-only boolean wrapper and obsolete no-op/reporter fixtures are removed. Resource ownership, settings format, close policy, command ordering and test-case coverage are unchanged. M6.6 remains the final explicit lifecycle verification checklist.
