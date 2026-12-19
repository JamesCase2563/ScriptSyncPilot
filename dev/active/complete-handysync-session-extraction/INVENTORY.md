# HandySync extraction dependency inventory

Recorded: 2026-12-13. Source baseline: `53500f7`, branch `issue/86-complete-handysync-session-extraction`.

Scope: repository-wide C# reference searches, followed by inspection of the HandySync production paths and affected test fixtures. This records static dependencies, not a build/test result or completed behavior characterization. Implementation milestones remain in [PLAN.md](PLAN.md).

Source roots used below:

- [HandySync production](../../../src/ScriptSyncPilot.HandySync/)
- [Application test project](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/)

Line numbers describe this baseline and will move during implementation. No production code is changed by this inventory.

## Summary of ownership and construction

MainForm is the only production implementation of all six host interfaces: IHandySyncSessionHost, IHandyConnectionHost, IHandyPlaybackHost, IHandyDevicePollHost, IHandyDisconnectHost and IHandyShutdownHost. MinimalForm implements only IHandySyncSessionView. Both forms implement that view interface.

Program.Main constructs MainForm with loaded/fallback settings and a client factory. MainForm constructs the sole production HandySyncSessionController (lines 415–421), passes itself as the session host, registers itself as a view, and attaches itself as the playback host. MinimalForm receives that existing controller and registers itself; it creates no controller/client/timer of its own.

Tests have one no-MainForm controller factory in HandySyncSessionBoundaryTests.CreateController (line 376). It supplies TestHost and no-op connection delegates. TestConnectionHost and TestPlaybackHost are separate fakes in that file. TestView there and AdjustingPollView in DeviceControlPollingTests are the other view implementations. There are no separate polling, disconnect or shutdown host fakes: those tests currently use MainForm.

## Host interface consumers

### IHandySyncSessionHost

Historical definition: IHandySyncSessionHost.cs (removed in M6.5). MainForm implementation: lines 78–112. The controller retains this interface as Host from construction.

| Member(s) | Production consumer and effect |
| --- | --- |
| Log | Controller relative-seek failure, disconnect drain reporting, offset/stroke writes; MainForm persists through AppLog and appends visible log text |
| ApplyAcceptedOffset | Controller.SetOffset and ReadAndAdoptDeviceControlsAsync; synchronously changes MainForm slider/settings/label and republishes state |
| ApplyAcceptedStrokeRange | Controller.SetStrokeRange, ReadAndAdoptDeviceControlsAsync and successful debounced stroke write; changes MainForm slider/settings/label and republishes state |
| SetOffsetState / SetStrokeState | Controller initial reads, capability failures and debounced write outcomes; directly change form labels, without publishing those semantic states |
| Post | MainForm calls its own explicit host implementation from OnMpvDisconnected, UpdatePlaybackView and cross-thread CompleteDisconnectUiState. The controller does not call Host.Post. It depends on a live form handle and drops work while closing/disposed |
| Settings / Script / IsClosing / LifetimeCancellation / SetStatus / SetPlaybackControls | No production invocation through this interface. MainForm still implements them; tests read Script and the boundary fake implements the entire contract. SetPlaybackControls here is the older three-argument signature, distinct from the active four-argument playback-host method |

The accepted-value callbacks are synchronous calls into the form, not queued through Host.Post. Their state authority still resides in form controls/settings; replacing the callback must preserve update ordering and non-notifying slider rendering.

### IHandyConnectionHost

Baseline definition: `IHandyConnectionHost.cs` (removed in M4.5; see the migration update below). MainForm implementation: lines 189–220.

| Member(s) | Production consumer and effect |
| --- | --- |
| ConnectionKey / IsClosing / Script / CreateHandyClient | Controller.TryCreateHandyClient validates prerequisites, then constructs using the trimmed current textbox key |
| Script / ScriptVersion | EnsureCurrentScriptInstalledAsync, IsCurrentScript and ShouldContinueScriptSetup capture/revalidate selection across upload/setup |
| SetConnectionStatus | TryCreateHandyClient, PrepareDeviceAsync and EnsureCurrentScriptInstalledAsync; MainForm.SetStatus queues text/state publication |
| SetDeviceControlsSupported | PrepareDeviceAsync / ReadFirmwareGateAsync clear or establish capability UI state; MainForm disables sliders and publishes |
| ReportConnectionFailure / Log | ReportConnectionFailure and preparation/firmware/clock/setup diagnostics; form renders status and persists logs |
| Settings / LifetimeCancellation | No production reads through this interface; controller operations use their own lifetime and explicit linked cancellation |
| SetConnectionControls / SetHandyReady | No production callers. Connection orchestration instead mutates the buttons and _hsspReady directly. Boundary tests call fake methods explicitly |

Entry paths to these consumers: MainForm.ConnectHandyAsync → TryCreateHandyClient / PrepareDeviceAsync; MainForm.ReSetupScriptAsync and playback-host RestorePlaybackScriptAsync → EnsureCurrentScriptInstalledAsync. PrepareDeviceAsync also calls clock sampling, firmware gating, control adoption and script installation internally. ValidateFirmwareAndGateAsync is a test-facing wrapper around ReadFirmwareGateAsync; production preparation calls the private method directly.

### IHandyPlaybackHost

Historical definition: IHandyPlaybackHost.cs (removed in M5.3). MainForm implementation: lines 242–301.

| Member(s) | Production consumer and effect |
| --- | --- |
| HasScript / MpvPipe / IsPlaybackClosing | Controller.AttachMpvAsync admission/attachment and lifecycle checks; detach also checks closing |
| SetMpvSessionAttached / SetMpvSessionDisconnected | Attach/detach/failure/shutdown paths; update MainForm._mpvAttached and presentation/publication |
| OnMpvDurationChanged / OnMpvDisconnected | Closures registered by AttachMpvAsync on the captured MpvSession; MainForm checks identity and forwards duration rendering or queues controller.DetachMpvAsync |
| PlaybackReady / SetPlaybackReady | Playback context/admission, failure policy, detach restoration and shutdown; authority remains MainForm._hsspReady |
| SetPlaybackControls | Attach, video transport, pause observations and detach; updates button Enabled state then publishes the snapshot |
| SetPlaybackPosition / SetPlaybackDuration | Position observation, duration callback, detach/shutdown; MainForm.UpdatePlaybackView posts identity-checked waveform rendering |
| SetPlaybackFailure / Log | Playback status and safe diagnostics; MainForm.SetPlaybackStatus retains session identity across queued UI delivery |
| DeviceTimeMs / EstimatedServerTimeMs | Seek resync, periodic synchronization and resume; form computes position milliseconds and UTC plus controller.ClockOffsetMs |
| StopPlaybackDeviceAsync | DetachMpvAsync → MainForm.StopPlaybackDeviceAsync → device gate/current-client check/HsspStopAsync/release |
| RestorePlaybackScriptAsync | DetachMpvAsync → MainForm callback → controller.EnsureCurrentScriptInstalledAsync(this, client) |
| SetPlaybackSpeed | No production caller; rate handling goes through HandleMpvSpeedChangedAsync and the existing pause/failure/status path |

AttachPlaybackHost stores MainForm and hooks SyncTimer.Tick once. Controller no-host AttachMpvAsync/DetachMpvAsync/SetVideoPausedAsync use this stored host; the full form also calls explicit-host overloads. MainForm connection and replacement resumes call HandleMpvPauseChangedAsync(this, session, false). There is one playback-command generation; no obsolete MainForm playback handler implementation remains to migrate.

### IHandyDevicePollHost

Historical definition: IHandyDevicePollHost.cs (removed in M5.2). MainForm implementation: lines 132–187.

| Member(s) | Production consumer and effect |
| --- | --- |
| EnableDeviceControls / ShowSliderSettings | ReadAndAdoptDeviceControlsAsync; form enables controls and updates physical-range presentation/tooltips |
| CapturePollSnapshot | PollDeviceValuesAsync reads main slider adjustment flags; combines these with every registered view's IsAdjustingOffset/Stroke |
| AdoptOffset / AdoptStroke | PollDeviceValuesAsync updates main controls/settings/labels and publishes accepted values without writes |
| MarkOffsetApplied / MarkStrokeApplied | Poll recovery after successful eligible reads, including unchanged values |
| MarkOffsetUnknown / MarkStrokeUnknown | Endpoint-specific polling failure thresholds |
| UpdateTemperature | Temperature refresh and failure clearing; form formats text/colors |
| ReportPollFailure / Log | Poll failures, connection-time reads, capability and temperature diagnostics |

All members have active production callers in the controller. MainForm subscribes DevicePollTimer.Tick and Activated to PollDeviceValuesAsync(this). Preparation passes MainForm as the control host for ReadAndAdoptDeviceControlsAsync. Thus timer ownership is already in the controller but tick wiring still lives in the form.

### IHandyDisconnectHost and IHandyShutdownHost

Definitions: historical IHandyDisconnectHost.cs (removed in M6.5), historical IHandyShutdownHost.cs (removed in M6.2). MainForm implementations: lines 222–240.

| Contract/member | Production consumers |
| --- | --- |
| Disconnect.SetDisconnectingState | DisconnectDeviceCoreAsync clears readiness and button admission through MainForm, then publishes |
| Disconnect.SetDisconnectPendingState | Drain/stop deadline and retained-transport paths call CompleteDisconnectUiState(true) |
| Disconnect.SetDisconnectCompletedState | CompleteDisconnect publishes through the synchronization context captured by BeginDisconnect, then calls CompleteDisconnectUiState(false) when not closing. Its supplied status argument is ignored by MainForm |
| Disconnect.ReportDisconnectFailure | Stop, deferred observer and disposal failures → MainForm.LogStopFailure |
| Shutdown.SetShutdownStartedState | ShutdownCoreAsync sets closing and publishes through MainForm |
| Shutdown.SetShutdownPendingState / ReportShutdownFailure / SetShutdownCompletedState | ShutdownCoreAsync bounded transition/teardown paths; MainForm logs pending/failure, completion callback is empty |
| Shutdown.IsShutdownRequested | No production read; MainForm closing admission and controller shutdown-task sharing use their existing state directly |

MainForm.DisconnectHandyAsync supplies its disconnect host and existing drain/stop budgets. MainForm.FormClosing supplies all three shutdown/playback/disconnect hosts to ShutdownAsync. Shutdown can also call controller detach/disconnect operations directly rather than using the connection delegates. Deferred client retention and cleanup are controller-owned and must remain independent of form rendering.

## State publishers, subscribers and unused scaffolding

| Surface | Producers | Consumers/dependencies |
| --- | --- | --- |
| HandySyncSessionState.Publish | Sole production caller: MainForm.PublishSessionState (line 669) | State.Changed → controller.OnStateChanged → registered views; AttachView immediately delivers Current; equality deduplicates snapshots |
| MainForm.PublishSessionState | Accepted offset/stroke callbacks; EnableDeviceControls; poll adoption; connection control/readiness/capability callbacks; disconnect-start and shutdown-start; playback disconnect/control/status callbacks; EnterMinimalMode; settings-save failure; constructor completion; SetStatus's queued callback | Reads _mpvAttached, _status.Text, slider values/Enabled, button Enabled and controller resources/flags; this is the active authority problem |
| MainForm view subscription | Controller.AttachView(this) in constructor; DetachView on Dispose | OnSessionStateChanged only queues status text. Other full-view rendering happens through host callbacks, so MainForm is not yet a complete snapshot renderer |
| MinimalForm view subscription | AttachView in constructor; DetachView on Dispose | Current snapshot seeds local state; rendering sets sliders, button states and tooltips; queued delivery reads controller.State.Current. Adjustment flags remain view getters |
| HandyConnectionState / PublishConnectionState | No production publisher; boundary test publishes newer/stale generations | No ConnectionStateChanged subscribers anywhere; ConnectionState read by its boundary test. This is unused runtime scaffolding, not a second live workflow to preserve |
| controller.PublishLog | No production or test call sites | Would fan out to views; MainForm view callback calls Log and MinimalForm ignores messages. Actual controller logs go through host.Log, MainForm writes AppLog directly |
| MainForm.SessionState accessor | No callers | Controller.State is the active view/test access path |

The publication trigger list includes methods with no active caller (for example connection SetHandyReady). Retaining their implementation is not evidence that production uses them. Snapshot fields currently omit script/waveform data, readiness, temperature, capabilities and semantic applied/unknown states; those remain in separate fields/control callbacks.

## Connection delegates and input routes

MainForm passes two constructor delegates into the controller:

```text
Main/Minimal connection button
  → controller.ConnectHandyAsync → _connectHandy
  → MainForm.ConnectHandyAsync
  → controller preparation/installation/playback operations

Main/Minimal disconnect button
  → controller.DisconnectHandyAsync → _disconnectHandy
  → MainForm.DisconnectHandyAsync → controller.DisconnectDeviceAsync
```

The connect lambda returns whether controller.Handy is non-null after the form workflow; that is not a readiness result. MainForm internal failure paths call its private disconnect wrapper directly. The boundary-test factory supplies no-op delegates; FirstKeyConnectionTests, HandySyncErrorReportingTests and HandyApiTimeoutTests bypass the public command and reflect the private form connect method. HandyScriptSetupOrderingTests and compact integration exercise the public command path.

Other production routes to retain:

- Main attach/detach/play/pause buttons call explicit-host controller methods. Minimal status buttons call no-host methods using the stored playback host.
- HandyPlaybackShortcuts in both forms calls ToggleVideoPausedAsync and SeekVideoRelativeAsync. It retains text/slider exclusions and range-slider Space handling.
- Main slider ValuesChanged updates settings/labels and calls SetOffset/SetStrokeRange; Minimal slider events call those controller commands directly. Controller accepted-value callbacks still target MainForm.
- Main constructor's saved-file startup and Browse dialog call LoadScript. Main and Minimal file-drop handlers both target MainForm.OpenDroppedScript → LoadScript; Minimal still holds MainForm for window operations and this file route.
- Waveform.SeekRequested → MainForm.OnWaveformSeekRequested → private SeekMpvAsync → current mpv SeekAsync. This absolute-seek path has not been extracted.

## Remaining MainForm methods and lifecycle dependencies

| Method/path (baseline line) | Direct production callers | Dependencies and migration boundary |
| --- | --- | --- |
| LoadScript (701) | Constructor saved path, Browse handler, OpenDroppedScript | Funscript.Load, empty validation, _script, controller.ScriptVersion, path textbox, waveform, Log, readiness-based replacement scheduling → M3 |
| ReSetupScriptAsync (726) | LoadScript when _hsspReady | Captured client, readiness clear/restore, installation, shared playback resume, safe failure/disconnect → M3/M4 |
| ConnectHandyAsync (749) | Controller's _connectHandy lambda | Key/script validation, preparation, _disconnectCompletionStatus, readiness/buttons/status, shared playback resume, failure/disconnect → M4 |
| DisconnectHandyAsync (792) | Controller delegate, connection/replacement failure paths | Supplies host and budgets to DisconnectDeviceAsync → M4 |
| CompleteDisconnectUiState (803) | Disconnect completed/pending callbacks; recursive posted invocation | Offline editing, resets physical/temperature presentation, pending admission, failure-status retention → state decisions M4; rendering remains view |
| StopPlaybackDeviceAsync (268) | Playback-host callback from controller detach | Gate, lifetime, current-client check, stop/release → M5 |
| OnMpvDurationChanged / OnMpvDisconnected (281/286) | Captured controller mpv event closures | Identity checks, UI Post, duration rendering and detach request → M5 |
| OnWaveformSeekRequested / SeekMpvAsync (831/837) | Waveform event / adapter | Absolute seek, lifetime and safe failure message → M5; waveform event translation remains view |
| DeviceTimeMs / EstimatedServerTimeMs (851/849) | Playback-host methods | Time conversion and controller clock offset → M5 |
| UpdateView / UpdatePlaybackView / SetPlaybackStatus (303/315/324) | Playback-host rendering callbacks | UI dispatch/disposal and captured mpv identity, status publication → dispatch/state M2/M5; UI marshaling remains view |
| SetStatus / Log / LogStopFailure (652/611/795) | Host callbacks, connection/script/seek/close/settings paths | Status authority and logging policy move to session/services; controls and safe message presentation stay in views |
| FormClosing handler (552) | Windows close, MainForm.Close including compact non-user close forwarding | _allowClose/_isClosing forwarding, settings collection/save/load-error protection, save-failure retry, ShutdownAsync budgets, final Close → M6 |
| FormClosed handler / Dispose (603/394) | Window lifetime / using and application cleanup | Both call controller.Dispose; Dispose also disposes MinimalForm and detaches MainForm. Controller disposal is idempotent; consolidate composition ownership without losing deferred cleanup → M6 |

EnterMinimalMode/ExitMinimalMode, RestoreWindowSnapshot, ShowSpeedColorPreferences, label formatting, inline error presentation and shortcut overrides remain presentation responsibilities. Extract their reads of selected script/session data and preference persistence where required; do not move window geometry, drawing or opacity into the session.

## Test dependency and migration map

Paths below are relative to src/tests/ScriptSyncPilot.FunscriptEditor.Tests. These are all fixtures found using the forms/hosts/controller in this boundary. Some files also contain unrelated editor/client/control tests; migrate only the HandySync ownership-dependent cases.

| Fixture | Current coupling and behavior protected | Migration destination |
| --- | --- | --- |
| HandySyncSessionBoundaryTests.cs | No-MainForm controller factory plus TestHost/TestConnectionHost/TestPlaybackHost/TestView; fake stop/restore/ready state; direct State.Publish; direct PublishConnectionState; script identity/setup helpers, firmware late completion, disconnect preparation/drain and queued playback pause/speed checks | Keep session invariants without forms. Replace host-contract-only assertions and unused publisher test with production command/state tests; do not keep dead interfaces to satisfy fakes |
| HandyScriptSetupOrderingTests.cs | Reflects LoadScript/ReSetupScriptAsync, writes _hsspReady, reads PlaybackReady; injects client/mpv and installed versions. FailedWorkflowResumeDoesNotInvalidateNewerControllerSync covers both connect/replacement; other tests change selection during upload/setup | M3/M4 session workflows with controlled transports; retain shared-generation ordering assertions |
| FirstKeyConnectionTests.cs | Injected MainForm client/save dependencies, _connectionKeyBox/_script/_connectButton reflection, private ConnectHandyAsync invocation; first/promoted/edited/manual/removed key cases | Input collection/save wiring stays form integration; command input and validation move to M4/M6 session tests |
| HandySyncErrorReportingTests.cs | Reflects ConnectHandyAsync/LoadScript/SeekMpvAsync and fields _script/_mpvAttached/_status/_log/buttons; invokes OnShown/OnFormClosing; also uses controller attach/transport commands | Workflow failure/status/privacy decisions M3–M6; retain small inline presentation/startup dialog and close wiring coverage |
| HandyApiTimeoutTests.cs | Direct API tests plus MainForm workflow harness: private connect, _script/_hsspReady/_disconnectCompletionStatus/buttons/status/log; direct playback methods, controller gate/generation, DisposalCompleted, timers, mpv/client replacement | Keep direct API budgets; move workflow timeout/readiness/gate retention and stale failure cases to session tests. Preserve NonCooperativePlayTimeout_DrainsAndReleasesGateAfterUiDisposalWithoutPumping |
| DeviceControlPollingTests.cs | MainForm supplies poll/disconnect/playback/shutdown hosts. Reflects _script/_hsspReady/_isClosing, sliders/_dragging, labels/settings/tooltips/temperature and OnFormClosing; direct controller mutable flags/gates/ticks/versions/baselines/requests. AdjustingPollView supplies the second-view drag flag | M2/M4–M6 session tests for adoption/recovery, latest writes, stale sessions, hard deadlines, stop retention and shutdown. Keep presentation colors/labels and input lifecycle in targeted form tests; replace drag getter fake with explicit registration input |
| DeviceSliderControlTests.cs | Mixed pure conversion/firmware/control tests and MainForm initial adoption/write tests; reflects sliders/settings and pumps timers; directly calls ReadAndAdoptDeviceControlsAsync/ScheduleStrokeWrite | Keep control keyboard/mouse/render tests. Move capability/adoption/debounce and offline values into M2/M4/M5 session tests |
| PlaybackSpeedCommandTests.cs | HandySync cases construct form, reflect _hsspReady/_mpvAttached/buttons/status and drive controller playback methods/gate with fake client/mpv; also contains editor-only speed input cases | M5 session rate/gate invariants; retain button wiring; editor cases unchanged |
| MpvSessionReplacementTests.cs | HandySync_DropsQueuedNotificationsAfterSessionReplacement invokes playback-host duration/disconnect callbacks and controller position/rate callbacks; inspects waveform/status/_mpvAttached after queued delivery. Other tests are editor-specific | M2/M5 captured-session delivery tests plus waveform rendering integration; leave editor cases intact |
| ScriptDiagnosticsTests.cs | Mixed API diagnostics and MainForm firmware/install/replacement tests; _script/_log reflection, ReSetupScriptAsync invocation, controller versions and client injection; verifies visible and persistent logs exclude secrets/hosting URLs | Keep API tests. Move session diagnostic policy/workflows to M3/M4/M5; retain one log presentation integration |
| FunscriptFileDropTests.cs | Main/minimal drops use OpenDroppedScript; reads IHandySyncSessionHost.Script and controller.ScriptVersion/IsClosing; verifies invalid/multiple/unsupported input and preserved selection | Keep drag/drop routing tests; assert selected-script snapshot/command result rather than obsolete host.Script |
| MinimalFormTests.cs | Injects State.Publish for indicators/tooltips; calls poll-host EnableDeviceControls/AdoptOffset; reflects _script and compact controls/timer. Tests commands, one shared device/mpv, shutdown/save retry, X behavior, bounds, opacity and shortcuts | Keep UI-only tests and thin shared-session integration. Move core workflows out of form harness; replace direct host mutations with commands/session fixtures and snapshot renderer inputs |
| SettingsFailurePreservationTests.cs | Storage failure tests plus FormSaveFailure_CancelsClosingAndAllowsRetryWithoutStartingShutdown: invokes OnFormClosing, injects save/report callbacks, asserts IsClosing/LifetimeCts remain usable | Keep storage tests. M6 session close result/retry test plus form presentation/final-close wiring |

Shared test infrastructure to preserve: STA/message-loop pumping (Application.DoEvents), controllable HttpMessageHandler implementations, delayed/non-cooperative transport completion sources, synthetic mpv state/private property setup, temporary scripts/settings and safe-log capture. Session tests should replace form pumping with controlled dispatch where possible, while real WinForms integration still requires it. Do not replace delayed transport assertions with immediate-success fakes.

Adjacent regression fixtures without a host/form workflow dependency include HandyApiDeviceControlTests, HandyScriptTransferCharacterizationTests, HandySettingsCharacterizationTests, ProtectedSettingsTests, ProtectedConnectionKeyTests, ConnectionKeyCollectionTests, ConnectionKeyProtectorTests and HandySyncWaveformColorTests. Their API/storage/render contracts remain regression coverage; they do not justify keeping form workflow methods or host adapters. Common script parsing tests are also unchanged.

## Removal and preservation decisions from the inventory

- Remove or replace unused connection-state publication, PublishLog and unused host members during the relevant implementation milestone. Their declaration or fake-only tests do not establish an active production requirement.
- Replace active form state/host callbacks with session facts and commands before removing them. Preserve identity, generation, gate and cancellation checks at their current asynchronous boundaries.
- Retain semantic assertions when migrating tests. Remove assertions that merely prove a fake host setter or unused publisher works; replace them with the corresponding production command/state behavior.
- Characterization still needs to run: disconnected editing, status/readiness timing during setup/failure, and save retry. Static inspection shows both sliders are re-enabled by disconnect presentation, but this inventory is not runtime evidence for every transition.
- The build/test baseline and VERIFICATION.md remain separate pending M1 work. No tests, hardware trials or player trials were run for this documentation-only inventory.


## M3.2 migration update — 2026-12-15

The tables above record the pre-change inventory. Script workflow ownership has now moved:

- HandySyncScriptWorkflow owns selected script/path/revision, parsing/validation, installation and replacement. The controller forwards LoadScript and installation commands and supplies its existing dispatch, device gate, current-client checks, lifetime, shared playback handler and teardown. No second resource owner was introduced.
- MainForm.LoadScript remains solely to apply the accepted path and waveform (M3.3); MainForm.ReSetupScriptAsync is removed. Startup, Browse and both drop surfaces still enter through this adapter and the same session command. Connection orchestration and playback stop/restore adapters remain for M4/M5.
- IHandyConnectionHost no longer supplies Script/ScriptVersion; IHandySyncSessionHost no longer supplies Script; IHandyPlaybackHost no longer supplies HasScript. Admission/installation reads session selection directly. Tests use session selection rather than these removed host properties.
- Setup-ordering and safe-diagnostics integration tests now await LoadScript(...).SetupCompletion instead of reflecting the removed private replacement method. The old static host-script identity/continuation tests are removed; real workflow cases cover latest-selection installation, cancellation and stale-client results.
- Five new headless workflow cases cover out-of-order parsing, shared replacement completion/latest revision, upload failure, disconnect and client replacement during an upload that ignores cancellation. Existing late failed resume/newer synchronization coverage remains active.


## M3.3 migration update — 2026-12-15

- HandySyncScriptWorkflow prepares a detached HandySyncWaveformData during candidate processing, outside the dispatch commit, then commits it with script/path/revision. Its read-only action collection, duration and fitted speed range are reused across all subsequent snapshots and views for that revision. Load results no longer expose the mutable script.
- MainForm.LoadScript is removed. Startup and chosen Browse paths call SessionController.LoadScript directly; OpenDroppedScript retains its window-lifecycle guard and forwards both forms' drops to that command. The MainForm snapshot renderer applies path/waveform; the speed-color dialog receives snapshot action values. Neither form reads the selected mutable Funscript.
- ScriptWaveformControl.SetScript is replaced by SetWaveform; it retains no Funscript reference. Applying the same snapshot does not reset the playhead or recalculate the fit. Painting, column aggregation, media axis, mouse input and speed-color presentation remain in the control.
- Load/startup/error/setup-ordering tests call the session command rather than reflecting the removed adapter. Five new snapshot cases cover collection immutability/detachment, payload reuse and replacement, hidden/late views, MainForm stale/unchanged rendering, and control draw/seek/color behavior.
- Playback position/duration callbacks and stop/restore host callbacks retain their previous boundary for later tasks; this task changes selected-script waveform publication only.


## M3.4 migration update — 2026-12-15

- HandySyncScriptWorkflow retains the installation loop, latest-selection coalescing and stale-client rejection. Setup completion now rechecks cancellation before the guarded installation-record commit.
- MainForm's remaining connection orchestration calls CompleteDevicePreparation with its captured client, checks readiness admission, then uses the same client/version-bound session resume helper as script replacement. It no longer independently selects a client/session for the post-setup resume.
- Play/pause, seek and synchronization commands carry selected revision through gate waits and completion. ReportPlaybackFailure checks revision, session/client identity and shared command generation in the state commit; there is no second playback counter or failure policy.
- Twelve new HandySyncScriptSafetyTests cases exercise selection changes during setup (success/failure), stale setup success/failure after client replacement, cancellation, stale resume admission/gate waits and late resume/seek/sync failures against newer work. Existing form connection/replacement shared-generation and detach-restoration regressions remain active.


## M3.5 migration update — 2026-12-15

- Removed IHandyPlaybackHost.RestorePlaybackScriptAsync and its MainForm implementation. The session detach path now calls its existing installation workflow directly; there is no form round trip or substitute delegate for script restoration.
- Removed TestPlaybackHost.RestoreScript and restoration implementations from the boundary/safety fakes. The five detach readiness cases now exercise real session restoration: valid installed selection avoids re-upload; stale-version and wrong-client markers are repaired; upload/setup failures remain not ready and cannot play on subsequent attachment.
- Three new delayed-restoration cases cover upload/setup success and setup failure after a newer client becomes ready. The final detach commit rejects the old client rather than clearing the new client's readiness/status. Both command gates are released.
- Asynchronous headless boundary cases run on worker threads to avoid inheriting the WinForms context used by preceding UI fixtures; assertions and production dispatch semantics are unchanged.
- MainForm.LoadScript/ReSetupScriptAsync and host-provided script/revision inputs were already removed. Device-stop and playback observation/view callbacks remain for later ownership migration; M3.6's final verification task remains open.


## M4.1 migration update — 2026-12-16

- MainForm connect/attach buttons and MinimalForm connection/attachment actions now pass current key/pipe strings explicitly. Compact actions gather the current MainForm inputs on the UI thread; workers do not query hidden controls.
- IHandyConnectionHost.ConnectionKey and IHandyPlaybackHost.MpvPipe are removed. TryCreateHandyClient and both session commands require explicit strings. The remaining connection workflow delegate changed from Func<Task<bool>> to Func<string, Task<bool>>, and MainForm.ConnectHandyAsync takes that key through to the client factory. Its extraction remains M4.2 work.
- All direct test commands, test host implementations and controller-construction delegates migrated; no no-argument compatibility path remains. Existing request-header, edited/blank-key, timeout/error reporting, setup/resume ordering and compact-view cases still run.
- Eleven new HandySyncConnectionInputTests cases cover empty/whitespace inputs without saved-value fallback, deferred connection capture, both views capturing edited/blank keys before reentrant admission rendering, and both views capturing edited pipes before transition-gate waits. Local named-pipe servers verify attachment input without mpv; logs/snapshots are checked for input disclosure.


## M4.2 migration update — 2026-12-16

- Removed MainForm.ConnectHandyAsync/DisconnectHandyAsync and the Func<string, Task<bool>> / Func<Task> workflow delegates back to those methods. The session constructor now accepts one client factory; MainForm passes its injected factory directly and no longer stores or exposes it through a connection host.
- HandySyncConnectionWorkflow owns orchestration and firmware/error cleanup decisions, reusing controller preparation, latest-script installation/readiness, shared-generation resume and bounded/deferred teardown. Session internal connection services provide lifecycle/settings/logging and initial-read diagnostics; MainForm no longer implements IHandyConnectionHost.
- Direct disconnect, connection failure and script-replacement failure share the same session teardown implementation and drain configuration. MainForm retains IHandyDisconnectHost only as the existing shutdown diagnostics adapter; remaining playback/settings/shutdown boundaries retain their later tasks.
- Controller fixtures now supply client factories, not fake workflows. The two pending-workflow tests now block real fake HTTP requests to exercise admission/input capture. Diagnostics tests invoke the session's firmware operation without passing MainForm as a connection host. No workflow compatibility overload remains.
- Twelve new HandySyncConnectionWorkflowTests cases cover full headless success, firmware/HTTP/setup rejection and cleanup, stale success/failure, disconnect during retained initial connection/setup, blocked reconnect and diagnostic-observer replacement safety. Existing form integration, privacy, timeout/deferred teardown and connection/replacement resume ordering tests remain active.


## M4.3 operation/ownership audit - 2026-12-16

- Connection coordinator: calls the existing session PrepareDeviceAsync; it owns no HTTP client, semaphore, timer, transport or installation loop.
- Preparation: retains connectivity/firmware/mode sequencing, EstimateClockOffsetAsync (15 samples), ReadAndAdoptDeviceControlsAsync and EnsureCurrentScriptInstalledAsync. Device values flow through existing acceptance/health/settings commits, not writes or new form workflows.
- Installation: controller delegates to HandySyncScriptWorkflow.EnsureInstalledAsync; both preparation and final completion reuse its installed-client/version cache. Script replacement uses the current client without calling the client factory or repeating clock/adoption work.
- Resource owner: only HandySyncSessionController stores the client factory and owns DeviceCommandGate, SessionTransitionGate, DevicePollTimer and SyncTimer. Program/default MainForm constructors are composition entry points that supply a factory, not additional active owners. Connection services forward to that one injected factory.
- Five new cases in HandySyncConnectionWorkflowTests verify the audited contract through real fake-transport calls, including unchanged gate/timer references across reconnect. The existing staged M4.2 changes were preserved; M4.3 introduces tests/documentation only.


## M4.4 state publication update - 2026-12-16

- HandySyncSessionViewState now publishes IsDisconnectPending alongside connection phase, readiness, status and command availability. Begin/pending/completed teardown commits are session-owned and work before or without view delivery.
- DisconnectCompletionStatus is externally read-only. RetainDisconnectFailureStatus validates current client and generation, invalidates readiness and publishes status; the connection workflow no longer assigns a raw property. New clients clear stale retained failure reasons.
- Drain/stop/request retention commits pending state and registers deferred cleanup before reporting. Disposal/completion finalizers run even when a diagnostic callback throws; underlying active requests still retain gate/client ownership until completion.
- MainForm/MinimalForm have no readiness or disconnect-state publication callbacks. Existing shutdown/save lifecycle presentation callbacks remain for M6. The old dispatch test's raw failure-status assignment now uses the guarded session command.
- Thirteen HandySyncConnectionStateTests cases cover absent, hidden, queued and ended view delivery with normal/failure statuses; immediate/stop-budget/hard-request-timeout reporting failures; drain diagnostic failure; and stale retained-status rejection across client replacement.


## M4.5 final connection-contract audit - 2026-12-17

- Deleted IHandyConnectionHost, ConnectionServices and TestConnectionHost. The focused connection workflow takes only the session. Creation/preparation/firmware/clock/failure operations take explicit values/client references and use session dependencies directly.
- Initial ReadAndAdoptDeviceControlsAsync no longer takes IHandyDevicePollHost just to log; direct operation tests migrate to the hostless signature. Actual polling and temperature callbacks remain active and outside this deletion.
- IHandySyncSessionHost retains only Settings and Log. Its unused IsClosing/LifetimeCancellation members and Post forwarding are removed from MainForm and every fake. The remaining waveform forwarding caller invokes SessionController.PostToView with the same registered-view and captured-session checks.
- Removed IHandyShutdownHost.IsShutdownRequested/SetShutdownStartedState (unused) and SetShutdownCompletedState (no-op MainForm implementation), their form implementations and the completion call. Active SetShutdownPendingState/ReportShutdownFailure remain diagnostic-only; form save/close admission policy remains M6 work.
- Removed the error-reporting tests' method-name shim for the deleted MainForm.ConnectHandyAsync; connection cases call the session command directly. Migrated the callback-order test to the shared session logger and strengthened its assertion inside the diagnostic callback. No fake workflow or connection-host compatibility adapter remains.
- Retained contracts have real callers: IHandyDevicePollHost (poll/temperature diagnostics), IHandyDisconnectHost (teardown/shutdown error diagnostics), IHandyPlaybackHost (active timing/stop/render observations, M5), and IHandyShutdownHost (pending/failure diagnostics, M6).
- Five async value-health tests run on worker threads to avoid inheriting a UI fixture's synchronization context. Their assertions are preserved. No new cases or test-count reduction was needed.


## M5.2 polling/write boundary audit - 2026-12-17

- M2 already moved accepted offset/stroke values, device preferences, value health, physical bounds and temperature into session commits and immutable snapshots. Both forms render those facts; polling and write confirmation have no form mutation callbacks.
- Deleted the remaining diagnostic-only IHandyDevicePollHost and both test adapters. PollDeviceValuesAsync() and UpdateTemperatureAsync(client) now use the shared session logger. First-failure streak suppression and temperature-transition reporting retain their existing text/policy.
- DevicePollTimer.Tick is wired once in the session constructor. MainForm.Activated remains a refresh input that invokes the hostless session command; neither the hidden MainForm nor a form handle owns timer workflow wiring.
- Poll admission captures its client and busy flag on the session dispatcher. Failure counters, recovery-pending flags, health and temperature unavailability commit together with current-client/lifecycle rejection before diagnostics. Successful adoption and debounced write confirmation retain existing version/adjustment/cancellation checks and commit values/settings/health before observers.
- DeviceControlPollingTests, HandySyncAdjustmentTests and HandySyncValueHealthTests use the hostless poll/temperature signatures. Four async adjustment methods run on worker threads to avoid inheriting WinForms synchronization contexts; case counts/assertions are preserved. New absent/queued-view, timer-only and both-form rendering cases are recorded in VERIFICATION.md.


## M5.3 migrated host/compatibility audit - 2026-12-17

- Deleted IHandyPlaybackHost, MainForm's implementation, the standalone TestPlaybackHost, all fake presentation members and AttachPlaybackHost registration. Position/duration are session-owned snapshot facts; MainForm only renders them. The obsolete PostToView/UpdatePlaybackView callback bridge and its callback-only test expectations are removed; registration, ordering, disposal and stale-player coverage now exercise snapshots.
- Removed host-bearing playback/attachment/transport/context/failure signatures and their forwarding overloads. Setup resumes, timer ticks, both views and direct tests invoke the same session implementation. Shutdown no longer takes a playback host just to clear presentation; clearing the current player resets observation state.
- The session constructor wires SyncTimer once, independent of any host/view. Device polling/connection hosts were removed in earlier milestones; IHandySyncSessionHost retains Settings/Log. IHandyDisconnectHost and IHandyShutdownHost still have active teardown diagnostics/failure-order tests; save/close and diagnostic composition remain M6 work.
- Made ScheduleOffsetWrite/ScheduleStrokeWrite private and migrated direct tests to SetOffset/SetStrokeRange. Removed the unused paused notification argument, detach's unused stop bypass, duplicate attachment-clear calls and an unused transport-completion local.
- Source audit: exactly one _playbackCommandGeneration declaration, incremented by seek-resync, synchronization and play/stop; post-connection/replacement resumes enter the same play/stop handler with captured client/revision. The separate _playbackTransitionGeneration is solely an attach/detach lifecycle guard; script-load generation protects parse/selection ordering. Neither form has a playback implementation or command counter.


## M5.4 gate ownership audit - 2026-12-18

- The complete acquisition/release map is in [GATE-AUDIT.md](GATE-AUDIT.md): four transition and fifteen device acquisitions, one session owner for each semaphore, no production reverse nested acquisition, and explicit retained-request/deferred-teardown/disposal ownership.
- Added post-transition-wait lifecycle checks to attach/detach and an early attach generation check. Rejected queued work reaches the owning finally without opening IPC or modifying a player after close admission.
- Thirteen HandySyncGateOwnershipTests cases cover canceled/superseded queued transitions, nine canceled device-wait paths and final disposal blocked behind both permits. Existing transport-timeout, deferred teardown, diagnostic-failure, script cancellation and shutdown tests remain in the executed focused set. Results are in VERIFICATION.md.


## M5.5 playback/device boundary verification - 2026-12-18

- M5's complete requirement-to-test map is recorded in VERIFICATION.md. Existing session tests cover queued seek/sync pause/rate rechecks, detach version-aware installation/readiness, stale player/client/revision/generation callbacks and failures, canceled lifecycle work and pending poll recovery through either view.
- Added six HandySyncWriteOrderingTests cases for both offset and stroke: rapid debounce plus superseding an in-flight write whose transport completes successfully or fails late despite cancellation. They verify accepted values/preferences/health belong to the newest command, retained requests prevent overlap and only one newest confirmation is reported.
- No production boundary change was needed. M5 is complete; remaining application policy in MainForm is settings/close/composition work under M6, followed by the M7 integration/manual trial. Active disconnect/shutdown diagnostics retain their recorded callers; no removed host or second playback/write workflow was reintroduced.


## M6.1 explicit preferences/persistence adapter - 2026-12-18

- MainForm gathers HandySyncUiPreferences plus current key/pipe inputs and passes one session snapshot to HandySyncSettingsPersistence. The adapter prepares the existing model and invokes the injectable writer; no control reads or form callbacks establish persisted session values.
- Removed the form's direct close-time settings assignments and stored _saveSettings delegate, compact-window LocationChanged settings writes and color-dialog settings writes. Current UI preferences remain in the view until gathering; unopened compact geometry uses existing saved coordinates.
- The existing AppSettings instance/protector/protected-key collection, serializer, missing-script retention and in-memory failed-save behavior are preserved. MainForm still owns load-error skip policy, save-error presentation/retry and close admission for M6.2-M6.3; composition/disposal remains M6.4.
- Six new HandySyncSettingsPersistenceTests cases cover accepted-state versus stale controls, current UI preferences in full/minimal mode, optional geometry, protected key metadata/round trip and fresh-input retry. Existing settings protection/failure, workflow characterization, compact geometry and dispatch tests are retained; results are in VERIFICATION.md.


## M6.2 session-owned save/retry/close admission - 2026-12-18

- RequestCloseAsync is the only production close-workflow entry. It consumes explicit preferences/key/pipe inputs, prepares/saves through the injected adapter, enforces startup skip-save permission, rolls back admission/status on SettingsException and returns a typed close/error/duplicate result. Duplicate and reentrant attempts cannot overwrite the accepted attempt's inputs or save twice.
- MainForm's FormClosing handler now gathers input, presents SettingsError and calls final Close only for a permitted result. Removed form-owned settings-adapter state, writable closing/allow-close aliases, save/retry/skip policy, shutdown budgets and direct shutdown call. The session owns adapter/configuration and final close permission.
- ShutdownAsync is private; the old public host/budget signature and IHandyShutdownHost are removed. Shutdown diagnostics and the common disconnect stop reporter use the shared session logger. MainForm no longer implements IHandyDisconnectHost; its active low-level teardown/test callers remain for the later contract audit.
- Seven new HandySyncCloseCommandTests cover failed save then fresh retry, reentrant save/rollback, concurrent save admission, unreadable-startup skip, save-before-stop/duplicate pending stop and cleanup/reporting failure. Existing form/compact/save-protection/teardown tests retain their behavior. The poll admission test now sets closing state on the session rather than the removed form setter.


## M6.3 overwrite/live-session retry preservation - 2026-12-18

- Existing Program load-failure composition, immutable session save permission, RequestCloseAsync rollback and AppSettings atomic/protected save behavior required no production changes.
- Six new SettingsFailurePreservationTests cases exercise the actual form-to-session close path with real temporary files: malformed JSON, unavailable decryption and a startup lock released before closing; protection failure, partial staged write and denied file replacement followed by successful retry.
- Startup fallback never invokes the writer despite edited key/pipe/script/device values; original bytes remain unchanged with no staging residue. Real save failures leave protected entries/file bytes, player/client/readiness, timers, lifetime and gate availability intact before error presentation. Fresh-input retry persists new values/key while preserving surviving metadata and observes one stop before client disposal.
- Verification results and the requirement map are in VERIFICATION.md. Composition/final disposal, remaining contracts and comprehensive close-during-work verification remain M6.4-M6.6 tasks.


## M6.4 composition/lifetime ownership - 2026-12-18

- Program now runs/disposes one MainForm. Default loading/fallback and injected form constructors both use HandySyncApplication, which constructs the settings adapter, private Settings/Log host and one session. MainForm no longer implements IHandySyncSessionHost or allocates session state/controller/dispatcher.
- Owned dispatcher creation is deferred to CreateSession after WinForms initialization; explicitly injected dispatchers remain caller-owned. Constructor/client/save/reporting/drain injection is preserved, and the loader also permits injected load/client/save functions. Repeated session creation and creation after disposal are rejected.
- MainForm.Dispose is the only production call site for application disposal; constructor failure also uses it. Removed the FormClosed session-disposal request and the form's owned-dispatcher field. Application.Dispose is idempotent and is the only application-level caller of Session.Dispose; the session remains responsible for retained-operation/gate/client/player finalization.
- Session delivery is invalidated before view components are destroyed. MainForm now explicitly disposes its owned tooltip as well as compact view/input registrations. Borrowed dispatcher lifetime is preserved, and application DisposalCompleted exposes the session drain for verification without pumping.
- Ten HandySyncApplicationTests cases cover unused composition, owned/borrowed disposal, single client/save resources across both views, constructor-failure cleanup, injected load/skip-save policy and deferred finalization after UI teardown. Results and the context-lifetime correction are recorded in VERIFICATION.md.


## M6.5 final host/obsolete-helper audit - 2026-12-18

- Removed IHandySyncSessionHost, IHandyDisconnectHost, the composition Host and SessionDisconnectHost forwarder. Session construction now receives settings and Action<string> logging directly; disconnect helpers take an Action<Exception> reporter. Production uses the same session stop diagnostic, while failure-order tests retain explicit throwing/observing callbacks.
- Migrated every production/test constructor and reporting caller. Deleted unused no-op settings/logging fixture hosts and disconnect/reporter wrapper classes. Remaining recording fixtures hold settings and diagnostic observations; they implement no application host contract.
- Removed DetachView in favor of registration-token disposal, redundant form PublishViewState calls, the unused MainForm.SessionState alias, PublishLog/OnSessionLogMessage broadcast surface, unused shutdown-result record and a dead timeout assignment. The snapshot view contract has one callback. Existing snapshot/registration/delivery/cleanup assertions remain.
- Removed ValidateFirmwareAndGateAsync; firmware/diagnostic/gate tests call the same ReadFirmwareGateAsync operation as connection preparation, with its typed result. Removed an unused value-health fixture controller back-reference.
- Three headless async dispatch methods now use worker-thread execution to avoid inheriting a WinForms synchronization context; all cases/assertions are preserved. Source audit confirms no IHandy*Host, SessionDisconnectHost, obsolete log/registration/result/wrapper symbols, form publication request, duplicate playback implementation or additional resource owner remains. Actual build/test results are in VERIFICATION.md.


## M6.6 final close/lifecycle verification - 2026-12-19

- Existing close-command, real-file retry/protection, composition, gate/timeout, script/disconnect and compact tests map to all M6.6 requirements in VERIFICATION.md. No production changes were needed.
- Twelve new HandySyncCloseDuringWorkTests cases call RequestCloseAsync during active named-pipe attachment, initial connection setup, replacement upload/setup, debounced/in-flight offset/stroke writes and a cancellation-ignoring final stop. Setup completions include late success and failure.
- The tests verify save-before-shutdown-stop, prompt attachment unwind, retained transport/client/gate ownership, no late installation/readiness/play/write confirmation, deadline-based close permission, deferred cleanup after session delivery ends and actual stop-before-dispose ordering. Initial canceled setup retains the existing no-installed-client stop admission rule.
- M6 is complete. M7 still owns the final form responsibility audit, integrated verification/manual trial, permanent documentation wrap-up and PR/archive outcome.

## M7.1 form ownership audit - 2026-12-19

- [FORM-OWNERSHIP-AUDIT.md](FORM-OWNERSHIP-AUDIT.md) inventories every nontrivial responsibility in MainForm and MinimalForm, including StateCircleButton, constructors, event handlers, diagnostics, local pending/render state, registration helpers and disposal wiring. It compares them with each row of the target ownership table and identifies why retained view responsibilities belong there.
- Remaining startup exceptions: MainForm chooses and publishes settings/key-reentry status (F1), and uses a textbox/file-existence check to admit or skip the saved script load (F2). Redundant settings-to-slider normalization after session initialization is recorded as F3. The audit proposes behavior-preserving ownership changes; it does not implement them or declare the final boundary checks passed.
- No production/test code changed. Source, documentation-link, UTF-8 and whitespace checks are recorded in VERIFICATION.md. M7.2 and later integration/manual/permanent-documentation tasks remain pending.

## M7.2 availability/callback boundary confirmation - 2026-12-19

- The [M7.2 audit](FORM-OWNERSHIP-AUDIT.md#m72---availability-and-callback-boundary-confirmation) traces all eleven availability flags to canonical session facts, readiness to installed client/version/lifecycle, and adjustment adoption to registration notifications. Form control reads are limited to presentation and explicit command inputs; no control-derived availability producer exists.
- Traced core workflows, factories, persistence, dispatch, teardown reporters, snapshot delivery, logging and view input adapters. No core implementation routes through a form callback. The retained MainForm diagnostic sink and snapshot renderers are presentation outputs; compact drops route input through the thin main adapter into the same load command. No workflow host contract remains.
- Expanded the existing control-mutation test to both forms and seven lifecycle/capability/player states, comparing the whole projection before and after forced publication. All 146 focused cases passed. No production changes were needed; M7.1 startup findings and later integration/manual tasks remain explicit.

## M7.3 full integration build/tests - 2026-12-19

- At clean starting revision d28c737, built all five projects in src/ScriptSyncPilot.slnx and ran both complete test projects against that build. Build passed with no warnings/errors; 591 application and 100 Common cases passed, with no failures/skips or retries. The six additional cases since M6.6 are the expanded M7.2 control-independence regression.
- [VERIFICATION.md](VERIFICATION.md#m73-full-solution-build-and-complete-test-projects---2026-12-19) records actual results, commands, local TRX evidence and Windows/.NET environment. This is Debug build/automated verification; real mpv/Handy and manual window interaction, Release/publish, startup ownership follow-ups and later M7 tasks remain pending. No production/test code changed for M7.3.
