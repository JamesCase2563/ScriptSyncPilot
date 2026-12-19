# Complete HandySync session extraction

Status: M1–M5 and M6.1–M6.5 complete. M6.6 lifecycle verification and M7 integration/manual trial remain pending. Updated: 2026-12-18.

Issue: [#86](https://github.com/JamesCase2563/ScriptSyncPilot/issues/86). Parent: [HandySync GUI improvements #57](https://github.com/JamesCase2563/ScriptSyncPilot/issues/57).

Branch: `issue/86-complete-handysync-session-extraction`.

Design: [DESIGN.md](DESIGN.md). Baseline dependencies: [INVENTORY.md](INVENTORY.md). Follow the [development conventions](../../README.md).

## Scope

Finish moving HandySync application state and orchestration out of forms. Both views use the same session commands and published state; forms retain presentation, dialogs, input translation and window behavior.

Affected projects: ScriptSyncPilot.HandySync and its tests in ScriptSyncPilot.FunscriptEditor.Tests. Run Common tests as part of final solution verification; no Common implementation change or new project is planned.

Preserve existing playback/device behavior, cancellation and ordering, settings-save retry, bounded/deferred teardown, and minimal-mode behavior. GUI redesign, new features/recovery policies, and ScriptEditor extraction are excluded. The completed playback-handler extraction is baseline, not unfinished work.

## Milestones and tasks

Each implementation milestone must put its extracted boundary into production, migrate the relevant tests, and remove its superseded path. Keep compatibility adapters only while a later milestone still has a real caller.

### M1 - Design and baseline inventory

- [x] Read #86, current MainForm/controller contracts and permanent architecture.
- [x] Identify already completed playback extraction and remaining form workflows.
- [x] Write the target ownership and migration design.
- [x] Inventory all production callers and test dependencies for the host interfaces, state publishers, connection delegates and remaining form workflow methods; recorded in [INVENTORY.md](INVENTORY.md).
- [x] Establish the pre-change build/test baseline and record actual results in [VERIFICATION.md](VERIFICATION.md): solution build passed with 0 warnings/errors; 454 tests passed, 0 failed/skipped.
- [x] Characterize offline slider availability, script selection/setup failures, edited connection inputs, and close/save-failure behavior before changing ownership; recorded in [CHARACTERIZATION.md](CHARACTERIZATION.md), with ten new cases and 76 existing focused cases passing. Pending-disconnect view availability differs today; resolve explicitly in M2.

### M2 - Make session state authoritative

- [x] Introduce session-owned script/readiness/connection facts and a single immutable view-state projection with explicit command availability. Removed the unused connection-state publisher; readiness requires the installed current client/script revision.
- [x] Add the session dispatch boundary and ordered snapshot delivery without depending on a form handle. Projected state commits and registration changes serialize through an injected dispatcher; application-context delivery uses increasing revisions and registration guards. Teardown commits do not wait for presentation. See [VERIFICATION.md](VERIFICATION.md).
- [x] Move accepted values, status and value-health updates ahead of presentation callbacks; reconcile overlapping connection-state publication. Values, device preferences, typed health, temperature and physical metadata commit before snapshots/diagnostics. Removed state-setting host callbacks and the redundant disconnect presentation path; readiness/status now have one session authority.
- [x] Replace slider-adjustment getters with registered-view input notifications, including hide/capture-loss/unregister cleanup. Registration-scoped tokens store independent offset/stroke activity and visibility; both forms use the same slider event binding. Polling checks registered inputs inside its adoption commit and never queries a view/control.
- [x] Convert both forms to render snapshots without publishing state or writing values back; explicitly resolve the pending-disconnect availability discrepancy captured in CHARACTERIZATION.md. Both render availability, values and health from the snapshot; numeric input handlers only translate commands. Workflow/settings-save and waveform ownership continue in M3–M6.
- [x] Remove MainForm.PublishSessionState and form-owned application flags as their callers migrate. Script/path/revision, attachment, readiness, status, connection completion status and accepted slider values now belong to the session; form workflow orchestration remains for M3–M6.
- [x] Verify state/availability with hidden or absent views, stale queued rendering, poll recovery after adjustment, and rendering without device writes. Full application/Common suites pass (513 cases); 25 new adjustment cases cover registration lifetime, in-flight reads, native control events and both forms. Evidence and manual-trial limits are in [VERIFICATION.md](VERIFICATION.md).

### M3 - Extract script selection and replacement

- [x] Add one session load-script command for browse, startup and drops from either form. LoadScript owns file validation and selection admission; the forms render accepted path/waveform snapshots (M3.3); replacement moved to the focused session workflow in M3.2. Verified with 43 focused cases and the 424-case complete application suite; see [VERIFICATION.md](VERIFICATION.md).
- [x] Move parsing/validation, selected path/script/revision and replacement orchestration to session code and a focused script workflow. HandySyncScriptWorkflow owns selection, version-aware installation and replacement setup/resume/failure teardown using the existing session resources. MainForm only renders published path/waveform data; ReSetupScriptAsync and host-provided script/revision inputs are removed. See VERIFICATION.md for evidence and remaining M3 work.
- [x] Publish read-only waveform data once per selected script; keep drawing in the view. HandySyncWaveformData copies action values and precomputes duration/fitted speed range outside the dispatch commit; the accepted revision publishes one instance reused across later snapshots/views. MainForm renders from snapshots, and ScriptWaveformControl retains width-dependent drawing, speed-color preferences, media axis and seeking. The old MainForm.LoadScript adapter and mutable-script load result are removed. See VERIFICATION.md.
- [x] Preserve version-aware installation, stale-client rejection and shared-generation resume; prevent readiness after failed/current-version-mismatched setup. Setup recording rejects canceled/lifecycle-invalid results. Preparation completion validates its captured client and installed selected revision, reporting connected/not-ready on mismatch. Connection/replacement resumes retain setup client/version; playback commands recheck selected version after the gate and on completion, and failure admission checks identity/version/shared generation inside the state commit. Twelve new headless safety cases and existing ordering/detach regressions pass; see VERIFICATION.md.
- [x] Remove MainForm.LoadScript/ReSetupScriptAsync and script-related host dependencies once migrated. Both form methods and selection/revision host inputs are removed. Detach now invokes the session installation workflow directly; RestorePlaybackScriptAsync and its MainForm/test implementations are removed. Restoration completion cannot overwrite a newer client's readiness/status. The device-stop callback remains for the later playback workflow cleanup; see VERIFICATION.md.
- [x] Verify invalid/empty input retention, replacement during upload/setup, disconnect during replacement, setup failure and late failed resume after a newer command. All 137 M3 regression cases pass. Added ready-device rejection checks and retained upload/setup disconnect cases with successful/failed late transport completion. Final solution build is clean; 454 application and 100 Common tests pass. See the M3.6 evidence matrix in [VERIFICATION.md](VERIFICATION.md). No manual device trial was performed; that remains M7 work.

### M4 - Extract connection orchestration

- [x] Accept current key/pipe inputs explicitly; retain blank-input validation and safe diagnostics. Both forms gather current text at the action and pass it to ConnectHandyAsync(key) / AttachMpvAsync(pipe). Session commands normalize before workflow/transport use; key/pipe host getters and no-argument command paths are removed. Blank input remains rejected without saved-value fallback, and pending commands retain the captured input. Eleven new cases and both full suites pass; see VERIFICATION.md.
- [x] Move the complete connection workflow and failure/disconnect decisions into session code and a focused connection workflow. HandySyncConnectionWorkflow coordinates client creation, existing preparation, latest-script completion, guarded resume and firmware/error cleanup. Standalone and failure disconnect use session-owned teardown; MainForm connection/disconnect workflow methods and the delegates back to them are removed. Headless workflow and full-suite evidence are in VERIFICATION.md.
- [x] Reuse current preparation, capability adoption, clock sampling and installation operations; retain one client factory and gate owner. Audited the production call graph and added five regression cases proving preparation order, 15-sample clock adoption, slider/no-slider/capability-failure adoption without writes, cached installation, all-request gate ownership and factory/gate/timer reuse across replacement/reconnect. The M4.2 implementation already used these operations; no production changes were needed. See VERIFICATION.md.
- [x] Publish readiness and pending/completed disconnect state without UI callbacks establishing application facts. Readiness remains session-derived; disconnect admission, retained-work pending state (IsDisconnectPending), availability and completion/status commit through snapshots. Retained failure status is read-only externally and updated through a client/generation-guarded session command. Pending facts and deferred cleanup precede diagnostics; finalization publishes completion even if reporting throws. Thirteen new no-view/hidden/queued/ended-delivery and diagnostic-failure cases pass; see VERIFICATION.md.
- [x] Remove MainForm.ConnectHandyAsync, connection/disconnect workflow delegates and superseded host callbacks. Removed the remaining IHandyConnectionHost contract, ConnectionServices wrapper, host-bearing connection/initial-adoption operations and fake connection host. Session-host lifecycle/dispatch forwarding and dead shutdown-state callbacks are removed; active diagnostics/playback boundaries remain for M5/M6. Tests call session operations directly, including removal of the deleted-form-method test shim. Final build, focused regressions and both full suites pass; see VERIFICATION.md.
- [x] Verify attach/connect independence, no-slider/unsupported control cases, adoption without writes, stale connection completion, disconnect while connecting and deferred teardown blocking reconnect. Added three named-pipe cases for attach-first, connect-first and attach-during-connection; Handy disconnect preserves the attached player and playback commands. All 181 focused regressions, 507 application tests and 100 Common tests pass; solution build has no warnings/errors. See the M4.6 evidence matrix in [VERIFICATION.md](VERIFICATION.md). Manual hardware/player trials remain M7 work.

### M5 - Finish playback and device presentation boundaries

- [x] Move absolute seek, device-stop callbacks, time calculations and remaining mpv event forwarding into the session layer. Waveform input calls SeekVideoAbsoluteAsync; the session captures the player and suppresses obsolete/closing seek failures. Detach owns its device-gated stop; play/seek/sync use session time calculations. Duration/disconnect events route directly to session handlers. Removed lifecycle/stop/time/event-forwarding host members and form implementations; IHandyPlaybackHost retains only waveform presentation/logging for later cleanup. Script restoration remains in the M3 workflow. Four new cases, migrated privacy/stale-event tests, 183 focused regressions and all 611 full-suite tests pass; see [VERIFICATION.md](VERIFICATION.md).
- [x] Replace polling/write host mutations with session state commits and snapshot rendering. M2 already migrated accepted values, preferences, health and metadata; the remaining diagnostic-only poll host is now removed. The session wires its poll timer and owns hostless refresh/temperature commands. Poll failure counters, recovery flags and health/temperature changes commit together with current-client/lifecycle checks before diagnostics. Eleven new absent/queued-view, write-confirmation, timer and both-form rendering cases pass, alongside 134 focused regressions and all 622 full-suite tests. See [VERIFICATION.md](VERIFICATION.md).
- [x] Remove migrated host interfaces and compatibility members; retain no second playback implementation or command counter. Deleted IHandyPlaybackHost, its registration/overloads/fakes and the PostToView waveform bridge. Playback position/duration now commit as snapshot facts; MainForm renders changed observations while preserving local seek presentation. SyncTimer is wired once in the session. Write schedulers are private; direct tests use public commands. Removed unused pause/detach arguments and dead playback cleanup statements. Source audit confirms one playback-command generation and no form playback implementation; active disconnect/shutdown diagnostics remain for M6. All 265 focused and 625 full-suite cases pass; see [VERIFICATION.md](VERIFICATION.md).
- [x] Audit transition/device gate acquisition and cleanup ownership after the move. [GATE-AUDIT.md](GATE-AUDIT.md) accounts for four transition and fifteen device acquisitions, transition-before-device ordering and retained/deferred cleanup ownership. Added post-wait lifecycle checks to attach/detach and early superseded-attach rejection. Thirteen new ownership cases, 187 focused regressions and all 638 full-suite cases pass; the solution builds without warnings/errors. See [VERIFICATION.md](VERIFICATION.md).
- [x] Verify queued seek/sync pause/rate rechecks, detach installation readiness, stale callbacks/failures, write debounce/cancellation and pending poll display recovery. The M5.5 evidence matrix in [VERIFICATION.md](VERIFICATION.md) maps all requirements to executed cases. Added six headless offset/stroke ordering cases covering rapid debounce and late success/failure from canceled transport; only the newest write can confirm values/health. No production changes were needed. All 277 focused regressions and 644 full-suite cases pass; the solution builds without warnings/errors. M5 is complete; manual device/player trials remain M7 work.

### M6 - Complete settings, close and composition ownership

- [x] Gather UI preferences explicitly and combine them with session values through the settings persistence adapter. MainForm captures immutable compact-window/waveform preferences and explicit key/pipe inputs; HandySyncSettingsPersistence combines them with one accepted session snapshot and invokes the injectable writer. Removed form settings-field assignments during close, movement and color-dialog acceptance. Existing protected-key metadata, unreadable-save protection, failed-save in-memory/retry behavior and unopened geometry are preserved. Six new cases, 110 focused regressions and all 650 full-suite tests pass; build has no warnings/errors. Save/retry/close policy remains M6.2 work; see [VERIFICATION.md](VERIFICATION.md).
- [x] Move save/retry and close admission into one session command; keep dialogs and final window Close in MainForm. RequestCloseAsync owns adapter/save permission, duplicate/reentrant admission, failed-save rollback and private bounded shutdown, returning a typed close/error/duplicate result. MainForm only gathers inputs, presents errors and performs the permitted final Close; final permission is session-owned. Removed the public shutdown host path, IHandyShutdownHost and form disconnect/shutdown reporters. Seven new close-command cases, 180 focused regressions and all 657 full-suite tests pass; build has no warnings/errors. See [VERIFICATION.md](VERIFICATION.md).
- [x] Preserve unreadable-settings overwrite protection and save failure leaving the session alive and retryable. Added six real-file/form/session regressions covering malformed, undecryptable and transiently unreadable startup files, plus protection, partial-stage and denied-replacement save failures. Startup fallback never invokes the writer, even after editing; save failure preserves original bytes/key entries and the live player/device/timers, while fresh-input retry saves and stops before disposal. No production changes were needed. All 105 focused and 663 full-suite cases pass; build has no warnings/errors. See [VERIFICATION.md](VERIFICATION.md).
- [x] Arrange construction and final disposal through one composition path while retaining injectable dependencies. HandySyncApplication composes settings/persistence/private host, one session and an owned or borrowed dispatcher. Program/default/injected form entry points use it; MainForm.Dispose is the single production disposal route, also used on construction failure. Dispatcher creation is deferred until WinForms initialization; borrowed dispatchers remain caller-owned and retained session cleanup still drains without UI delivery. Removed FormClosed's duplicate session-disposal call and the form host implementation. Ten new composition cases, 189 focused regressions and all 673 full-suite tests pass; build has no warnings/errors. See [VERIFICATION.md](VERIFICATION.md).
- [x] Remove remaining form workflow host contracts and obsolete tests/helpers after all callers migrate. Deleted the settings/log and disconnect host interfaces, composition/session forwarders, reporter/no-op fixture wrappers, unused shutdown result, view-log broadcast, form state alias and unregister helper. Session dependencies/reporting are explicit settings/log/exception delegates; tests use registration tokens and the production firmware read. Forms no longer request snapshot publication. All existing cases/assertions are retained; 320 focused and all 673 full-suite tests pass, with a clean build. See [VERIFICATION.md](VERIFICATION.md).
- [ ] Verify duplicate close requests, save failure then retry, close during attachment/setup/write, bounded stop, cancellation-ignoring transport and stop-before-dispose.

### M7 - Integrate and verify

- [ ] Audit both forms against the target ownership table; document every remaining nontrivial form responsibility.
- [ ] Confirm command availability never reads Enabled/text/slider properties as session facts, and no core operation routes through a form callback.
- [ ] Run the full solution build and both test projects; record results, failures and any environment limitations.
- [ ] Manually trial full/minimal transitions during playback and connection, script drops/replacement, sliders and external changes, shortcuts, geometry, tooltips and opacity.
- [ ] Confirm compact X returns to MainForm, main close shuts down once, and settings save/retry works.
- [ ] Update permanent HandySync architecture to describe the implemented ownership and remaining form responsibilities.
- [ ] Record PR/outcome and archive this work folder when complete, following dev/README.md.

## Verification approach

During each milestone run the focused tests covering the changed behavior. Prefer session/service tests without MainForm; keep form tests for presentation and wiring. Preserve the existing delayed-transport tests rather than replacing them with success-only mocks.

Final commands from the repository root:

```powershell
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal
git diff --check
```

Record baseline and implementation results in [VERIFICATION.md](VERIFICATION.md). Record automated evidence separately from manual mpv/device trials; do not imply physical stopping or hardware behavior was verified by mocks.

## Decisions to resolve during implementation

- Use the existing WinForms application synchronization context behind an injectable session dispatcher; choose the smallest construction/lifetime mechanism that also supports no-form tests and cleanup after message-loop exit.
- Start by extending the existing view-state contract. Introduce focused nested records only where they clarify ownership or prevent repeated waveform allocation.
- Preserve existing disconnected editing semantics after characterization; any behavior change requires a separate explicit decision.
- Keep workflows app-local and share the existing resource owner. Extract collaborators around actual orchestration, rather than adding a second controller or a general-purpose framework.
