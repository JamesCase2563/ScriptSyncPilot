# HandySync session extraction verification

Updated: 2026-12-19. Issue: [#86](https://github.com/JamesCase2563/ScriptSyncPilot/issues/86).

Current milestone: M1–M6 and M7.1–M7.6 complete. The M6.6 final close/lifecycle results, M7 audits, full automated verification, manual full/minimal and close/settings trials, and permanent architecture update are recorded below; PR/outcome recording and work-folder archive remain.

## Pre-change baseline

Result: full solution build passed with **0 warnings and 0 errors**; **454 tests passed, 0 failed, 0 skipped** across both test projects. All commands completed successfully on their first run. No retries, filters or production/test code changes were required.

Baseline commit: `dce07e1d3a3e56b73e4b3b3ff048e0678fe8ce2c` on `issue/86-complete-handysync-session-extraction`. The working tree was clean before verification. This commit includes the accepted design, plan and dependency inventory; extraction implementation has not started.

Environment:

- Windows, reported OS version `Microsoft Windows 10.0.26300`.
- .NET SDK `11.0.100`; test targets `net10.0` and `net10.0-windows` (VSTest reports .NETCoreApp v10.0).
- Installed .NET 10 core and Windows Desktop runtime versions: `10.0.6` and `10.0.15`.
- Debug configuration, default build output locations, single MSBuild worker (`-m:1`).
- Run date: 2026-12-13, Europe/Oslo (UTC+01:00).

| Check | Actual result | Reported duration |
| --- | --- | --- |
| Complete solution build, including both apps, Common and both test projects | Passed; restore up to date; 0 warnings, 0 errors | 10.85 s |
| ScriptSyncPilot.Common.Tests | Passed: 100; failed: 0; skipped: 0 | 5 s test duration |
| ScriptSyncPilot.FunscriptEditor.Tests (includes HandySync tests) | Passed: 354; failed: 0; skipped: 0 | 23 s test duration |

TRX run timestamps: Common 11:49:55–11:50:02; application suite 11:50:07–11:50:33, local time. These include test-run overhead and differ from the test durations printed by VSTest. TRX counters also report no aborted, inconclusive or not-executed tests.

### Commands executed

From the repository root, in this order:

```powershell
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-baseline.trx" --results-directory .verification/issue-86-baseline
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=applications-baseline.trx" --results-directory .verification/issue-86-baseline
```

The tests used the assemblies produced by the immediately preceding successful build. Both complete test projects ran without a test filter.

After completion, the TRX files were moved into the existing Git-ignored artifacts area to retain local evidence without adding generated reports to the change:

- `artifacts/issue-86-baseline/common-baseline.trx`
- `artifacts/issue-86-baseline/applications-baseline.trx`

These reports are local artifacts and are not committed. This document retains the command/results summary for review.

## Scope and remaining verification

This establishes the automated pre-change baseline only. Existing tests cover application/UI behavior as well as session, transport, script and settings behavior; passing them does not complete the separate M1 characterization task or the extraction acceptance criteria.

No manual mpv playback session, physical Handy trial, full/minimal-mode trial or visual inspection was performed for this baseline. Physical stop behavior and live service/device compatibility are not verified by these results.

M1 characterization is recorded below. Record implementation milestone results and final integration/hardware evidence here as work proceeds; do not treat this baseline as post-change verification.

## M1 behavior characterization — 2026-12-13

Production baseline: `053a390a7d31508af1c06676c0b559886a52da4e`. Working tree was clean before this task. Production code remains unchanged; added HandySyncWorkflowCharacterizationTests and documentation only. Same Windows/SDK environment as the baseline above.

Findings and case-by-case evidence: [CHARACTERIZATION.md](CHARACTERIZATION.md). Notable existing inconsistency: during pending disconnect the main sliders are enabled while snapshot availability disables compact sliders; both recover after teardown. This is recorded for an explicit M2 decision, not fixed here.

| Run | Result | VSTest duration |
| --- | --- | --- |
| Initial new characterization fixture | 9 passed, 0 failed/skipped | 552 ms |
| Existing focused regression selection | 76 passed, 0 failed/skipped | 10 s |
| Final new fixture after adding pending-disconnect case | 10 passed, 0 failed/skipped | 787 ms |

The final coverage is **86 distinct passing cases** (76 existing + 10 new), not the sum of the initial and final fixture runs. The second fixture run expanded coverage; it was not a failure retry. The test build succeeded without compiler diagnostics. No production changes were made to satisfy assertions.

Commands executed from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter FullyQualifiedName~HandySyncWorkflowCharacterizationTests --logger "trx;LogFileName=workflow-characterization.trx" --results-directory artifacts/issue-86-characterization
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~FirstKeyConnectionTests|FullyQualifiedName~HandySyncErrorReportingTests|FullyQualifiedName~SettingsFailurePreservationTests|FullyQualifiedName~MinimalFormTests|FullyQualifiedName~DeviceSliderControlTests|FullyQualifiedName~HandyScriptSetupOrderingTests|FullyQualifiedName~FunscriptFileDropTests|FullyQualifiedName~DisconnectClearsDeviceSpecificStrokeDetails|FullyQualifiedName~UploadTimeout_DoesNotSendHsspSetupOrPlay|FullyQualifiedName~FirmwareReadTimeout_AbortsConnect" --logger "trx;LogFileName=existing-workflow-characterization.trx" --results-directory artifacts/issue-86-characterization
```

The first command ran twice: before and after adding the pending-disconnect case. Its local TRX now contains the final ten-case result; VSTest reported the expected report overwrite warning. Reports are retained under Git-ignored `artifacts/issue-86-characterization/`.

New cases exercise offline keyboard edits in each view, missing/empty/malformed script rejection, clearing a saved key, upload/setup replacement failures, pending-disconnect availability/recovery, and save failure with a connected client followed by successful close. Existing selected cases cover device adoption and disconnect reset, key/header/persistence semantics, setup ordering, failure diagnostics, compact transitions and close/settings behavior.

No hardware, remote service or manual player/GUI trial was performed. Source-only observations are identified in CHARACTERIZATION.md. The complete solution/test baseline above remains the pre-change full-suite evidence; this task ran focused application tests for characterization rather than rerunning unrelated tests.

## M2 — Session facts and immutable projection

Production starting commit: `f114a473c3d67904e0b594eb614dc821bf50b654`. Implemented the session-facts/projection task and removed MainForm's state publisher/owned script, readiness and attachment fields. Remaining M2 dispatch, adjustment registration and semantic value-health work is not marked complete.

The controller now owns selection/path/revision, readiness, preparation/connection admission, attachment observations, status, disconnect completion status and accepted offset/stroke values. One HandySyncSessionViewState projection publishes connection phase, script metadata, readiness and explicit connect/disconnect/attach/detach/play/pause/edit availability. Readiness requires the installed current client and selected script revision. Client replacement clears preparation/readiness; connection remains distinct from readiness when a selected script needs setup.

Both forms render availability from that projection. Rendering does not establish application facts. MainForm.PublishSessionState and the unused HandyConnectionState publisher/record were removed. Accepted command/poll values commit before presentation callbacks; status no longer waits for a form handle to exist. The remaining host callbacks still handle settings/labels/workflows and are deferred to later tasks.

Intentional baseline corrections:

- Pending disconnect disables sliders in both views and rejects slider commands; completed teardown restores offline editing. The characterization regression now asserts this shared rule.
- Replacement client fixtures must explicitly model their own selected/installed script before asserting readiness; inheriting the previous client's ready flag is no longer valid.
- Current-session status commits immediately. Replacement tests assert that work arriving/completing after replacement cannot change the state already committed before replacement; queued waveform/duration delivery still rejects replaced sessions.

New/updated boundary tests cover immutable prior snapshots, readiness/version mismatch, no-view accepted values/status, closing command rejection, duplicate connection admission while preparation is pending, controls being unable to overwrite session facts, and transport availability while detach waits on the transition gate. Existing playback ordering, timeout/deferred teardown, polling recovery, settings-save retry and minimal-mode integration tests remain in the full application suite.

| Final check | Actual result |
| --- | --- |
| Full solution build | Passed; 0 warnings, 0 errors; 3.53 s |
| Common tests | 100 passed; 0 failed/skipped; 5 s |
| Application tests on final code | 368 passed; 0 failed/skipped; 17 s |
| Combined automated coverage | **468 passed, 0 failed, 0 skipped** |
| git diff --check | Passed |

Commands for final evidence, from repository root:

```powershell
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-projection
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=applications-verified.trx" --results-directory artifacts/issue-86-projection
git diff --check
```

During implementation, an initial application run had 14 failures from old field/control-based fixture setup, fixtures treating a replaced/uninstalled client as ready, the pending-disconnect expectation, and the former queued status expectation. These were migrated while retaining stale-target, installation-order and failure-diagnostic assertions. Subsequent full application runs passed 365, then 367, then 368 cases as additional boundary tests were added. Two development builds caught a removed method reference and a test resolving the editor's MainForm rather than HandySync's; both were corrected before the final clean build. Intermediate TRX reports and final reports remain local under Git-ignored `artifacts/issue-86-projection/`.

The Common run preceded the final transport-availability notifications/test addition; Common code and tests did not change. The final application run used the last full solution build including those changes. No manual player/device trial was performed. Serialized session dispatch, snapshot revision ordering and explicit adjustment-input lifetime remain pending M2 work; this result does not claim that those boundaries have been implemented.

## M2 — Session dispatch and ordered delivery (2026-12-14)

Starting commit: `7ecad802f89f8edce736bb3c04de7104da4a08f6`. Working tree was clean at task start. Implemented an injectable session dispatcher, serialized projected-state commits/registration changes, and ordered application-context notification delivery. State publication assigns monotonically increasing revisions, deduplicating unchanged facts independently of the input revision. Registrations cancel queued work on detach/dispose; renderers reject older frames. Program owns the production application-context dispatcher, with a standalone-form fallback and a context-free default for no-form controller tests.

State commits and retained-client cleanup complete without pumping UI messages or awaiting notification delivery. Disconnect completion now commits its final status and clears retained failure state before presentation; stale completion presentation cannot overwrite a replacement connection. MainForm's handle-based session Post implementation and its unused UpdateView helper were removed. Queued mpv disconnect uses captured session identity; queued view/waveform work uses captured registration plus the existing session checks. Accepted-value presentation reads committed state instead of recommitting an older callback argument.

Eleven new HandySyncDispatchTests cases cover:

- Worker commits without pumping and FIFO snapshot/revision delivery on the controlled context.
- Equal-state deduplication and 100 concurrent script selections with coherent metadata/revisions.
- Detach/reattach registration invalidation for both snapshots and posted callbacks.
- Reentrant observers preserving delivery order across views.
- Disposal/ended-context suppression of queued work without blocking state commits or cleanup.
- Commit and rendering without creating MainForm's handle; both renderers rejecting older snapshots.
- Disconnect completion/status preservation without UI delivery and rejection of stale completion presentation after client replacement.

| Check | Actual result |
| --- | --- |
| Final full solution build | Passed; 0 warnings, 0 errors; 0.66 s |
| Complete application test suite | 379 passed; 0 failed/skipped; 18 s |
| Complete Common test suite | 100 passed; 0 failed/skipped; 5 s |
| Combined automated coverage | **479 passed; 0 failed; 0 skipped** |
| git diff --check | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter FullyQualifiedName~HandySyncDispatchTests --logger "trx;LogFileName=dispatch-boundary.trx" --results-directory artifacts/issue-86-dispatch
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --logger "trx;LogFileName=dispatch-integrated.trx" --results-directory artifacts/issue-86-dispatch
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-dispatch
git diff --check
```

The focused command initially passed eight dispatch cases. Three additional renderer/disconnect cases were then added, and the full application suite passed all 379 cases on the final source. Before that, an initial integration run had 366 passes and two failures: UI assertions assumed that completed transport cleanup also meant presentation had rendered. Those tests now explicitly pump until the relevant presentation is delivered. Canonical completion status was moved before delivery, preserving failed-connect status even without a running message loop. No failures remain. Local TRX reports, including `dispatch-first.trx`, remain under Git-ignored `artifacts/issue-86-dispatch/`.

No physical Handy, external service or manual mpv trial was used. Existing non-cooperative transport/disposal, gate ordering, stale playback callback, polling recovery and save/retry tests passed as part of the full application suite. Explicit adjustment-input registration and semantic value-health/remaining host-workflow migration are still pending; this completes the dispatch/delivery task, not all of M2.

## M2 — Accepted values, status and value health (2026-12-14)

Starting commit: `ce6c635d13b81e776128e033581f807bb5138a07`. Working tree was clean at task start. Completed the accepted-values/status/value-health task and snapshot rendering boundary; registered interaction inputs and the final M2 verification remain pending.

The session now commits accepted offset/stroke values and their in-memory device preferences together with typed health. The snapshot also carries physical stroke bounds, a copied immutable physical-settings record, motor temperature, temperature availability and band. MainForm formats those facts; MinimalForm includes the same semantic health in slider tooltips. Rendering never writes device preferences back. Closing gathers accepted device values from the session snapshot even if presentation is queued.

Removed the accepted-value/health/capability/temperature setters from session and polling host contracts. Connection hosts now supply inputs/factory/logging; playback hosts no longer own readiness, status, attachment/control setters; disconnect hosts no longer publish pending/completed state. There is one connection/health/status projection. Disconnect completion reopens admission and publishes final status through snapshots, with no separate presentation acknowledgement. Readiness/connection status commit together after preparation. Playback failure readiness/status and settings-save error status commit before reporting.

Polling still separates failure streaks from pending health recovery. Successful unchanged reads during either view's adjustment leave unknown health pending; eligible adoption or a confirmed write restores health. Poll commits recheck the captured client and current edit/write state at the dispatch boundary. Write confirmation/failure rechecks client, cancellation and write ownership before publishing. Replacing a client clears old health/physical/temperature metadata. Setup installation facts and read/write diagnostics are ordered after their corresponding commits.

Nine new HandySyncValueHealthTests cases exercise the boundary without MainForm:

- Offline accepted values and device preferences are committed before snapshot observers.
- Initial adoption publishes values, health, physical metadata and preferences before diagnostic callbacks; temperature is session-owned.
- Unknown health survives successful unchanged reads during adjustment and recovers when eligible, independently for offset and stroke.
- Successful/failed offset writes publish applied/not-confirmed state before reporting.
- Client replacement/disconnect clear old device health and metadata with no view registered.
- Connection failure status precedes its diagnostic callback.
- A client replaced while adjustment state is captured rejects the old poll's commit and preserves accepted preferences.

Existing fixtures now supply canonical session health/installed-script facts instead of setting form labels or fake readiness setters. Old fake-only setter assertions were replaced with production state assertions. The save-failure test additionally checks that the error callback sees the already committed status. Pending-disconnect integration waits for UI delivery explicitly after canonical completion.

| Final check | Actual result |
| --- | --- |
| Full solution build | Passed; 0 warnings, 0 errors; 3.75 s |
| Complete application suite | 388 passed; 0 failed/skipped; 18 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Combined automated coverage | **488 passed; 0 failed; 0 skipped** |
| git diff --check | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter FullyQualifiedName~HandySyncValueHealthTests --logger "trx;LogFileName=value-health-boundary.trx" --results-directory artifacts/issue-86-value-health
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=applications-verified.trx" --results-directory artifacts/issue-86-value-health
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-value-health
git diff --check
```

The focused run initially passed eight cases. The ninth poll-commit race case was added before the final full build/application run. Earlier integration runs exposed 27 obsolete fixture/presentation assumptions, then one asynchronous-render wait; those were migrated. Subsequent complete application runs passed 387 cases, then the final 388. A cleanup build caught one remaining call to the removed private disconnect-completion argument; it was corrected before the final clean build. Local TRX reports preserve these runs under Git-ignored `artifacts/issue-86-value-health/`.

The Common run preceded the last HandySync poll-commit regression test/guard; Common source and tests did not change. The final application run used the last complete solution build. No manual hardware/player trial was performed; existing gate ordering, deferred transport teardown, script setup ordering, stale playback, save/retry and compact-mode tests all passed. Remaining workflow/settings-save ownership and registered adjustment inputs are outside this completed step.

## M2 — Registered slider-adjustment inputs (2026-12-14)

Starting commit: `2d85476e17d66a70e5e9a941ffe3074dc14c38ee`. Working tree was clean at task start. Completed the registered-input task and final automated M2 checks. M3–M6 workflow extraction remains pending.

Removed IsAdjustingOffset/Stroke from the view contract and removed DevicePollSnapshot/CapturePollSnapshot from the polling host. The session no longer enumerates views to query controls. AttachView returns a token with per-value adjustment flags and explicit visibility; input updates, registration cleanup and polling-adoption decisions serialize through the dispatcher. Hidden registrations clear their inputs and ignore begin notifications. Detach/dispose invalidates prior tokens, including after the same view is reattached. Session disposal clears all inputs; later notifications are harmless.

Both forms use HandySyncSliderInputs, which owns the registration and translates local slider/owner events. DeviceSliderControl emits adjustment transitions separately from numeric changes. Begin precedes an actual value edit; release/capture loss ends the drag once. Hide/disable/handle destruction/disposal cancel capture and end activity. Hidden controls reject queued mouse-down events. Showing a view cannot rearm an old drag. Programmatic SetValues remains silent; keyboard and accessibility value edits continue using existing edit versions and debounce rules.

Twenty-five new HandySyncAdjustmentTests cases cover:

- Independent offset/stroke activity across views and two views adjusting the same value.
- Hide/unregister/token disposal cleanup, idempotent attach, and stale token notifications after reattachment/session disposal.
- A begin notification arriving while a polling read is awaiting its response.
- Begin/value/end event ordering, silent rendering, and end-once control lifecycle cleanup.
- Real WinForms capture/visibility events in both forms, stationary drags without value changes, release/capture loss/hide/mode switches, stroke input routing, and no stale rearming after show.
- Polling after cleanup adopts remote values using GET requests only; interaction cleanup does not schedule device writes.

Existing poll/health recovery tests now use registration notifications rather than private _dragging fields or fake adjustment getters. The former getter-capture replacement test now changes the client while its response is pending, retaining stale-client coverage without a getter hook. The full suite also retains absent-view state, stale snapshot delivery, unknown-health recovery, settings retry, compact geometry/opacity, shortcuts and teardown/gate checks.

| Final check | Actual result |
| --- | --- |
| Full solution build | Passed; 0 warnings, 0 errors; 8.23 s |
| Complete application suite | 413 passed; 0 failed/skipped; 19 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Combined automated coverage | **513 passed; 0 failed; 0 skipped** |
| git diff --check / local documentation links | Passed |
| Source search for removed getters/snapshot/capture helper | No C# references remain |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter FullyQualifiedName~HandySyncAdjustmentTests --logger "trx;LogFileName=adjustment-boundary.trx" --results-directory artifacts/issue-86-adjustment
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-adjustment
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-adjustment
git diff --check
```

The initial full application run passed all 388 existing cases after migration. The focused new fixture passed 25 cases. The final complete build and both test suites include the hidden-input guard and the fixture cleanup that gives each fake client one active session owner. No failed test runs or failure retries occurred during this task. Reports remain local under Git-ignored `artifacts/issue-86-adjustment/`.

No physical Handy, remote service or manual mpv/player trial was performed. The UI tests drive WinForms events and native capture using fake HTTP responses. These complete the automated M2 acceptance checks; later milestone integration/manual hardware evidence remains M7 work.

## M3.1 — One session load-script command (2026-12-15)

Starting commit: `394a57418b293254640b24958d86eeb4dbc49c78`. Working tree was clean at task start. Added HandySyncSessionController.LoadScript and routed the existing startup, Browse and both drop paths through it. File parsing/empty-action validation now have one production call site in HandySync; lifecycle admission and successful selection commit are session-owned. Failure retains script/path/revision and uses the existing safe diagnostic. The accepted result captures script/path/version and whether the existing adapter must continue device setup.

Scope: MainForm.LoadScript remains a production adapter for path/waveform presentation and the existing ReSetupScriptAsync continuation. No new session-to-form workflow callback was introduced. Focused script-workflow extraction, replacement orchestration, independent read-only waveform publication and eventual adapter removal remain unchecked M3 tasks. Startup retains its existing saved-path existence check; the synchronous parsing behavior and drop-format filters are unchanged.

Eleven new HandySyncScriptLoadCommandTests cases cover command use without a view, selection-before-success-reporting, missing/empty/malformed input retention and safe logging, rejection during close/disposal/lifetime cancellation, ready/unready replacement result semantics, and startup/chosen-Browse-path application to the existing waveform adapter. The Browse test exercises the handler's adapter after a path is chosen; it does not automate the native OpenFileDialog. Existing full/compact drop tests exercise both drop surfaces, and existing setup-ordering/failure tests retain the replacement behavior.

| Check | Actual result |
| --- | --- |
| Focused load/drop/setup/characterization/error-reporting cases | 43 passed; 0 failed/skipped; 1 s |
| Full solution build | Passed; 0 warnings, 0 errors; 7.56 s |
| Complete application suite | 424 passed; 0 failed/skipped; 20 s |
| git diff --check / local documentation links | Passed |
| HandySync Funscript.Load source search | One call site, inside the session command |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncScriptLoadCommandTests|FullyQualifiedName~FunscriptFileDropTests|FullyQualifiedName~HandyScriptSetupOrderingTests|FullyQualifiedName~HandySyncWorkflowCharacterizationTests|FullyQualifiedName~HandySyncErrorReportingTests" --logger "trx;LogFileName=script-load-focused.trx" --results-directory artifacts/issue-86-script-load
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-script-load
git diff --check
```

All runs passed on their first attempt; no retry or test-expectation weakening was needed. Reports remain local under Git-ignored `artifacts/issue-86-script-load/`. Common source/tests did not change and its test suite was not rerun for this subtask; the full solution build included that test project. No manual player/device trial was performed. This completes M3.1 only, not the rest of M3.


## M3.2 — Focused script workflow and replacement ownership (2026-12-15)

Implemented on `issue/86-complete-handysync-session-extraction`, starting from `e7c903d` (M3.1). HandySyncScriptWorkflow now owns file parsing/validation, selected script/path/revision, version-aware installation and replacement orchestration. It uses the existing session dispatcher, current client, device-command gate, cancellation lifetime, playback-command generation and disconnect teardown. MainForm.ReSetupScriptAsync is removed; MainForm.LoadScript only applies the accepted path/waveform and rejects an already superseded result. Script state no longer comes from connection, playback or session host inputs. Read-only waveform publication and removal of its remaining form adapter are still M3.3/later M3 work.

A ready-client replacement starts automatically from LoadScript and exposes SetupCompletion. Later selections on that client share the replacement task; the installation loop rejects an obsolete upload, stops an obsolete setup and installs the latest revision. Readiness is committed only for the current client and installed selected version. Resume uses the existing controller playback handler. A failed upload/setup retains the newly selected script while using session-owned teardown; a stale failure cannot disconnect a newer client. Connection preparation and detach restoration reuse the same installation workflow without reading script state through a form.

Five new headless cases cover older parsing completing after a newer request, shared replacement/latest selection during upload, failed replacement, disconnect during replacement and replacement-client rejection after a noncooperative upload fails. Existing upload/setup ordering, safe diagnostics, lifetime cancellation, startup/Browse/drop wiring, file rejection/retention, detach readiness and late failed resume after a newer synchronization command remain covered. The two former static host-script identity/continuation tests were removed in favor of exercising real installation behavior. Total application cases increased from 424 to 427.

| Check | Actual result |
| --- | --- |
| New headless workflow fixture (initial isolated run) | 5 passed; 0 failed/skipped; 90 ms |
| Final solution build | Passed; 0 warnings, 0 errors; 1.58 s |
| Complete application suite | 427 passed; 0 failed/skipped; 19 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| git diff --check | Passed |

Commands for the final checks, from repository root:

```powershell
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-script-workflow
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-script-workflow
git diff --check
```

Intermediate results: the first focused run stalled in the newly asynchronous load-command fixture because it inherited a WinForms synchronization context without a message pump. Interrupting the runner left its testhost holding the test DLL, causing two attempted builds to fail with MSB3027/MSB3021; the identified testhost was stopped. Hang-diagnostic reruns then identified the new parsing test inheriting the same context, and a temporary message-pumping fix leaking context into an existing queued-playback test. The final headless cases run on worker threads, without changing production synchronization behavior or weakening assertions. Four focused runs were aborted (one manually, three by hang diagnostics); the subsequent full application run completed normally. During removal of the obsolete host Script property, one build also reported nine expected unmigrated test references; those callers now read session selection and the final build is clean.

Final TRX reports remain local under Git-ignored `artifacts/issue-86-script-workflow/`. No manual mpv/device trial was performed; fake transports verify ordering/state and do not establish physical hardware behavior. This completes M3.2 only; the remaining M3 checklist stays open.


## M3.3 — Read-only waveform publication (2026-12-15)

Implemented on `issue/86-complete-handysync-session-extraction`, starting from `036cc5a` (M3.2). HandySyncWaveformData owns a detached, array-backed read-only action collection with immutable value-type elements, script duration and fitted speed range. Candidate preparation/copying/fitting runs outside the short dispatch commit. A successful selection commits one payload with path/revision; subsequent projections and view attachments reuse it. Invalid or obsolete candidates cannot replace the selected payload.

MainForm renders the published path/waveform through the existing ordered snapshot/revision guard. Its private LoadScript adapter is removed; startup and chosen Browse paths now invoke the session command directly, while OpenDroppedScript retains lifecycle input filtering for both drop surfaces. HandySyncScriptLoadResult no longer exposes the mutable script. The speed-color preferences dialog consumes snapshot values too. ScriptWaveformControl retains no Funscript reference: SetWaveform accepts the read-only payload and ignores the same instance. Drawing, width-dependent min/max and speed aggregation, preferences, media-duration axis, playhead and mouse seeking remain in the view. Playback position/duration delivery and the playback host restoration adapter remain unchanged for later tasks.

Five new HandySyncWaveformSnapshotTests cases cover:

- Action collection rejects mutation, cannot change the selected script, and remains stable if the source script changes after copying; duration and fitted range match the copied values.
- Status/value/projection updates and rejected loads retain the same payload; a newly accepted revision gets a fresh payload even for equal action values.
- Hidden and late-attached views share the selected payload without another copy.
- MainForm renders selection without a form load adapter, retains playhead across unrelated snapshots, resets it on a new selection, and rejects an older path/waveform revision.
- The control draws nonempty/empty snapshots, uses media duration when known, falls back to script duration for seeking, preserves playhead for the same payload and retains manual/fitted speed-color behavior.

Existing waveform column/color tests, queued-dispatch ordering, startup/Browse/drop wiring, load rejection, replacement setup ordering and the complete application suite remain active. Migrated tests call the session command rather than reflecting the removed form method.

| Check | Actual result |
| --- | --- |
| Focused waveform/load/drop/setup/dispatch cases | 40 passed; 0 failed/skipped; 1 s |
| Final solution build | Passed; 0 warnings, 0 errors; 0.63 s |
| Complete application suite | 432 passed; 0 failed/skipped; 19 s |
| git diff --check / changed local documentation links | Passed |
| HandySync form/control mutable-script source search | No SelectedScript reads in either form; no Funscript reference or SetScript method in ScriptWaveformControl |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncWaveform|FullyQualifiedName~HandySyncScriptLoadCommandTests|FullyQualifiedName~FunscriptFileDropTests|FullyQualifiedName~HandyScriptSetupOrderingTests|FullyQualifiedName~HandySyncDispatchTests" --logger "trx;LogFileName=waveform-focused.trx" --results-directory artifacts/issue-86-waveform --blame-hang-timeout 30s --blame-hang-dump-type none
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-waveform
git diff --check
```

All M3.3 build/test runs passed on their first attempt. TRX reports remain local under Git-ignored `artifacts/issue-86-waveform/`. Common source/tests are unchanged and were not rerun for this subtask; their 100-case passing result is recorded under M3.2, and the full solution build includes the Common test project. No manual mpv/device trial was performed. This completes M3.3; the remaining M3 checklist stays open.


## M3.4 — Installation, readiness and shared-generation resume safety (2026-12-15)

Implemented on `issue/86-complete-handysync-session-extraction`, starting from `dbea567` (M3.3). The existing installation loop already followed selection changes across upload/setup and rejected obsolete clients. This task closes completion gaps and verifies those ordering guarantees:

- Setup completion rechecks cancellation before recording installation. The installation commit validates current client, lifecycle and cancellation, so a canceled/obsolete completion cannot establish the selected installation. Older successful setup versions remain distinguishable from the selected version and are stopped/replaced by the loop.
- CompleteDevicePreparation validates the expected client and installed selected version in its commit. A stale client cannot modify preparation/readiness/status. A version mismatch keeps readiness false and reports "Handy connected; script not ready", rather than claiming "Handy ready". MainForm checks the completion result.
- Both connection and script replacement resume call the same session helper with the setup client/version. Admission and post-gate checks reject a different client/revision, and pause/rate are still read after the gate opens. Play/pause, seek and synchronization observations retain the selected revision through asynchronous completion.
- Playback failure admission checks session/client identity, selected revision and the shared playback-command generation inside the state commit. An old failed command cannot clear readiness for a newly installed revision, and an older failed resume cannot suppress a newer queued synchronization command. No new gate, timer, resource owner or playback generation was introduced.

Twelve new headless HandySyncScriptSafetyTests cases cover selection during setup with latest-setup success/failure; old-client setup success/failure after a ready replacement client is installed; canceled setup; stale resume version/client admission and version change during its gate wait; an old failed resume after a newer queued sync; and late play/seek/sync failure after a newer script installation. These cases use controlled fake transports and awaitable signals, without MainForm or a UI message pump. Existing upload/setup ordering, detach installation-readiness, pause/rate gate checks, disconnect/cancellation and form connection/replacement generation regressions remain active.

| Check | Actual result |
| --- | --- |
| Initial focused safety/workflow/setup/boundary run | 51 passed; 0 failed/skipped; 581 ms (included the first 10 new safety cases) |
| Final headless safety fixture | 12 passed; 0 failed/skipped; 106 ms |
| Final solution build | Passed; 0 warnings, 0 errors; 0.55 s |
| Complete application suite, final source | 444 passed; 0 failed/skipped; 20 s |
| git diff --check / changed local documentation links | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncScriptSafetyTests|FullyQualifiedName~HandySyncScriptWorkflowTests|FullyQualifiedName~HandyScriptSetupOrderingTests|FullyQualifiedName~HandySyncSessionBoundaryTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=script-safety-focused.trx" --results-directory artifacts/issue-86-script-safety
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter FullyQualifiedName~HandySyncScriptSafetyTests --logger "trx;LogFileName=safety-final.trx" --results-directory artifacts/issue-86-script-safety
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-script-safety
git diff --check
```

All M3.4 runs passed. Two intermediate full application runs passed 442 cases before the final source audit extended the guards/tests; the last run passed all 444. Reports remain local under Git-ignored `artifacts/issue-86-script-safety/`. Common source/tests are unchanged and were not rerun; their 100-case passing result remains recorded under M3.2, and the solution build includes that test project. No manual mpv/device trial was performed; transport tests establish ordering/state rather than physical device behavior. This completes M3.4 only. Remaining host cleanup and the final M3 verification checklist remain open.


## M3.5 — Remove script-related form/host dependencies (2026-12-15)

Implemented on `issue/86-complete-handysync-session-extraction`, starting from `1a58307` (M3.4). Detach now calls EnsureCurrentScriptInstalledAsync directly on its owning session, reusing HandySyncScriptWorkflow and the existing client, gate and lifetime. IHandyPlaybackHost.RestorePlaybackScriptAsync, its MainForm implementation and the test fake restoration delegates are removed. MainForm.LoadScript/ReSetupScriptAsync and host-provided script/selection/revision inputs remain absent after their earlier migrations. No replacement delegate or form round trip was introduced. The separate device-stop callback remains for the later playback workflow cleanup.

The five existing detach-readiness cases now invoke real session installation rather than optionally skipping it through a host fake: an installed selected script avoids upload; stale-version/wrong-client installation markers are repaired; upload/setup failures remain not ready and cannot play on the next attachment. Three new delayed-restoration cases complete upload/setup successfully or fail setup after a newer client becomes ready. They exposed the old detach finalizer clearing the newer client's readiness/status. The final readiness/status update is now a single commit guarded by its original client identity, preserving the newer installation, readiness and status and releasing both gates. Stale restoration errors remain silent for the newer connection.

| Check | Actual result |
| --- | --- |
| Focused boundary/safety/device-polling regressions, final fixture | 100 passed; 0 failed/skipped; 8 s |
| Final solution build | Passed; 0 warnings, 0 errors; 1.38 s |
| Complete application suite | 447 passed; 0 failed/skipped; 20 s |
| Source audit | No RestorePlaybackScriptAsync/RestoreScript, ReSetupScriptAsync or private MainForm.LoadScript references in HandySync production/tests |
| git diff --check / changed local documentation links | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~HandySyncScriptSafetyTests|FullyQualifiedName~DeviceControlPollingTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=restore-focused-final.trx" --results-directory artifacts/issue-86-script-host-cleanup
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-script-host-cleanup
git diff --check
```

Intermediate result: the first combined focused run passed 73 cases before hang diagnostics aborted it in the existing queued-playback boundary test. Its continuation inherited the WinForms synchronization context from the preceding UI fixture. The six asynchronous headless boundary cases now execute on worker threads, matching the existing headless safety/workflow fixtures, without changing their assertions or production dispatch behavior. The same 100-case focused selection and then the full 447-case application suite completed normally. Reports remain local under Git-ignored `artifacts/issue-86-script-host-cleanup/`.

Common source/tests are unchanged and were not rerun; their 100-case passing result remains recorded under M3.2, and the solution build includes that test project. No manual mpv/device trial was performed. This completes M3.5; the final M3 verification checklist remains open.


## M3.6 — Final script-workflow verification (2026-12-15)

Verified on `issue/86-complete-handysync-session-extraction`, starting from clean commit `771ea2f` (M3.5). No production source changes were needed. Added seven regression cases: three ready-device variants of the missing/empty/malformed file rejection tests, and four disconnect cases spanning retained upload/setup transport with successful/failed late completion. Existing assertions and regression cases remain active.

### Requirement-to-test map

| M3.6 requirement | Exercised tests | Evidence |
| --- | --- | --- |
| Invalid/empty input retention | [HandySyncScriptLoadCommandTests](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncScriptLoadCommandTests.cs): RejectedLoadPreservesSelectedScriptPathRevisionAndSnapshot; [HandySyncWorkflowCharacterizationTests](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncWorkflowCharacterizationTests.cs): RejectedSelectionPreservesScriptPathAndRevision | Missing/empty/malformed input preserves selected script identity, path, revision, waveform and snapshot. All three rejection modes now run offline and with an installed ready device; readiness is retained and no device command is allowed. Existing lifecycle rejection and form/drop wiring cases also pass. |
| Replacement during upload | [HandyScriptSetupOrderingTests](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandyScriptSetupOrderingTests.cs): ScriptSelectionChangesDuringUpload_OnlySetsUpLatestSelectedScript; [HandySyncScriptWorkflowTests](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncScriptWorkflowTests.cs): NewSelectionDuringUploadSharesReplacementAndInstallsLatestRevisionWithoutAView | The obsolete upload never reaches setup; the loop uploads and sets up the latest CSV. Stop/upload/setup trace ordering, installed revision, readiness and shared completion are asserted. |
| Replacement during setup | HandyScriptSetupOrderingTests: ScriptSelectionChangesDuringSetup_StopsOldSetupBeforeInstallingLatestScript; [HandySyncScriptSafetyTests](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncScriptSafetyTests.cs): SelectionDuringSetupCannotBecomeReadyUntilItsOwnSetupSucceeds | An old setup is followed by stop/upload/setup for the latest selection. Readiness is rejected while its installed revision is stale; latest-setup success restores readiness and failure does not. |
| Disconnect during replacement | HandySyncScriptWorkflowTests: DisconnectRetainsReplacementTransportUntilItSettlesThenStopsBeforeDisposal; FailedOrObsoleteReplacementCannotRestoreReadinessOrDisconnectANewerClient | New four-case matrix blocks upload/setup, ignores cancellation, then returns success or fails after disconnect. Teardown reports pending, reconnect stays unavailable, the gate stays held, and clients are retained until transport settles. Exactly one deferred final stop runs before device/hosting disposal. Selection/path/revision/waveform survive, installation markers clear, readiness stays false, both gates release and reconnect becomes available. |
| Setup failure | HandySyncWorkflowCharacterizationTests: FailedReplacementKeepsNewSelectionButDisconnectsAndClearsReadiness; HandySyncScriptSafetyTests: SelectionDuringSetupCannotBecomeReadyUntilItsOwnSetupSucceeds / CanceledSetupCannotRecordInstallationOrBePromotedToReady; [ScriptDiagnosticsTests](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptDiagnosticsTests.cs): ActualSetupAndReplacement_KeepVisibleAndPersistentLogsSecretFree | Upload/setup failure retains the new selection, clears readiness and follows disconnect policy. Cancellation cannot record the selected installation. Device/transport/malformed-upload errors keep both log surfaces free of credentials and temporary URLs. |
| Late failed resume after a newer command | HandyScriptSetupOrderingTests: FailedWorkflowResumeDoesNotInvalidateNewerControllerSync (connection and replacement); HandySyncScriptSafetyTests: LateFailedReplacementResumeCannotInvalidateNewerWork | A blocked resume fails after a newer synchronization command queues. The newer command reaches the device, readiness remains true and the existing form integration verifies periodic sync stays enabled. Additional revision guards reject late play/seek/sync failures after a newer script installation. |

The focused run also includes snapshot immutability/rendering, session dispatch/boundary, stale-client restoration, drop handling and error-reporting regressions. The full application suite includes timeout/shutdown, deferred teardown, gate cancellation, device polling, slider, minimal-form and remaining editor regressions.

### Actual results

| Check | Actual result |
| --- | --- |
| Load/workflow fixtures including the seven added cases | 23 passed; 0 failed/skipped; 375 ms |
| Complete M3 regression selection (11 fixtures) | 137 passed; 0 failed/skipped; 2 s |
| Final solution build | Passed; 0 warnings, 0 errors; 1.36 s |
| Complete application suite | 454 passed; 0 failed/skipped; 19 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 554 passed; 0 failed/skipped |
| Source audit | No obsolete form LoadScript/ReSetupScriptAsync or restoration-host callback/fake delegate references in HandySync production/tests |
| git diff --check / changed local documentation links | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncScriptLoadCommandTests|FullyQualifiedName~HandySyncScriptWorkflowTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=script-final-gaps.trx" --results-directory artifacts/issue-86-m3-final
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncScriptLoadCommandTests|FullyQualifiedName~HandySyncScriptWorkflowTests|FullyQualifiedName~HandySyncScriptSafetyTests|FullyQualifiedName~HandyScriptSetupOrderingTests|FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~HandySyncWaveformSnapshotTests|FullyQualifiedName~HandySyncWaveformColorTests|FullyQualifiedName~HandySyncWorkflowCharacterizationTests|FullyQualifiedName~FunscriptFileDropTests|FullyQualifiedName~ScriptDiagnosticsTests|FullyQualifiedName~HandySyncErrorReportingTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m3-regressions.trx" --results-directory artifacts/issue-86-m3-final
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-m3-final
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-m3-final
git diff --check
```

All M3.6 build/test runs passed on their first attempt, with no retries, hangs or assertion weakening. Reports remain local under Git-ignored `artifacts/issue-86-m3-final/`. M3 is complete: production script selection, immutable waveform publication, version-aware installation, replacement/resume and restoration now use the session-owned workflow, and superseded form/script-host paths are removed. Connection orchestration, device-stop and playback presentation callbacks, settings/close ownership and final integration remain M4–M7 work. No manual mpv/device trial was performed; fake-transport tests establish ordering and state, not physical device behavior. Manual integration remains explicitly pending in M7.


## Review corrections — connection completion and startup path (2026-12-16)

Starting commit: `040108b`, with a clean working tree. Both findings in [REVIEW.md](REVIEW.md) are marked `Status: Proposed fix` and implemented locally.

1. A selection made after initial connection installation but before readiness completion could be left uninstalled because the client was not ready and no replacement workflow was active. MainForm now awaits CompleteDevicePreparationAsync. The session's focused script workflow installs the current selection and retries when readiness completion detects another selected revision. Client/lifecycle checks reject stale completion; failures propagate to the existing connection failure/disconnect path. The completed revision is returned for the existing client/version-guarded resume helper. Five ConnectionCompletionCatchesUpSelectionMadeAfterInitialInstallation cases cover success, upload/setup failure, stale client and no script, using the exact installed-but-not-ready state at the reported boundary.
2. Empty snapshots could erase an unavailable startup path and closing could persist that empty textbox. Rendering now retains the saved-path display until a script is accepted, and saving uses an accepted session path or retains the existing setting. Four UnloadedStartupPathSurvivesRenderingAndSaveUntilASelectionIsAccepted cases cover missing/invalid files, unrelated rendering, save/close and successful replacement of the saved path. The absent/invalid file never becomes a loaded session script.

The fixes reuse the existing session device gate, installation loop, readiness commit, playback generation and settings-save behavior. No new resource owner or form workflow callback was added. The permanent HandySync architecture describes the corrected connection completion and startup-path behavior.

| Check | Actual result |
| --- | --- |
| Focused safety/characterization/load/setup-ordering tests | 49 passed; 0 failed/skipped; 1 s |
| Full solution build | Passed; 0 warnings, 0 errors; 3.27 s |
| Complete application suite | 463 passed; 0 failed/skipped; 19 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 563 passed; 0 failed/skipped |
| git diff --check / changed local documentation links | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncScriptSafetyTests|FullyQualifiedName~HandySyncWorkflowCharacterizationTests|FullyQualifiedName~HandySyncScriptLoadCommandTests|FullyQualifiedName~HandyScriptSetupOrderingTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=review-focused.trx" --results-directory artifacts/issue-86-review
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-review
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-review
git diff --check
```

All correction build/test runs passed on their first attempt, without retries or assertion weakening. Reports remain local under Git-ignored `artifacts/issue-86-review/`. No manual mpv/device trial was performed. M4–M7 remain pending; these corrections do not complete connection orchestration or settings/close extraction.


## M4.1 — Explicit current key/pipe inputs (2026-12-16)

Starting commit: `bd49bdb`, with a clean working tree. Both forms now gather current key/pipe text as UI input translation and pass strings to ConnectHandyAsync(key) / AttachMpvAsync(pipe). The session normalizes the captured values and carries them through the remaining explicit-key connection delegate/client factory or the asynchronous attachment gate. IHandyConnectionHost.ConnectionKey, IHandyPlaybackHost.MpvPipe and parameterless session command overloads are removed; production callers and test fakes/delegates migrated together. Current edited values, including intentionally blank inputs, never fall back to saved settings.

Blank keys retain the existing key-required diagnostic/status without invoking the connection workflow. Blank pipes retain the existing safe actionable attach-failure diagnostic/status without creating a session or waiting for a gate. Credentials and pipe names were not added to published state or logs. Existing fixed connection/attachment diagnostics and lifecycle admission remain in place. MainForm's complete connection workflow, settings/lifecycle inputs, client factory and disconnect delegate remain for later M4 tasks.

Eleven new HandySyncConnectionInputTests cases cover:

- Empty and whitespace keys/pipes reject commands despite nonempty saved settings. Blank commands do not create clients/sessions or consume gate ownership.
- A deferred connection workflow receives the trimmed key captured at admission, even after its source variable and saved key change; duplicate pending admission is rejected.
- Main and compact buttons capture edited keys before a reentrant Connecting snapshot changes the textbox. Blank input still rejects the command after the textbox becomes nonblank; successful admission uses the original edited key. Keys never appear in logs or snapshots.
- Main and compact attachment buttons capture an edited pipe, trim it, and retain it while waiting for the transition gate even after another textbox edit. A local named-pipe server proves the captured pipe is used; neither the pipe nor its later edit is read back by a worker host getter or published in state/logs. These tests use IPC test doubles, not an external mpv process.

Existing FirstKeyConnectionTests continue verifying saved-key initialization, manual/edited key factory/header behavior and first-key save semantics. Characterization retains deliberately blank edited input, and the migrated compact, attachment error/privacy, setup/resume ordering and shutdown/timeout regressions remain active.

| Check | Actual result |
| --- | --- |
| Migrated key/characterization/error/boundary/compact regressions | 87 passed; 0 failed/skipped; 5 s |
| New explicit-input fixture | 11 passed; 0 failed/skipped; 782 ms |
| Final solution build | Passed; 0 warnings, 0 errors; 1.40 s |
| Complete application suite | 474 passed; 0 failed/skipped; 21 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 574 passed; 0 failed/skipped |
| Source audit | No host.ConnectionKey/host.MpvPipe reads, removed host getter implementations, or parameterless ConnectHandyAsync/AttachMpvAsync calls remain |
| git diff --check / changed local documentation links | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~FirstKeyConnectionTests|FullyQualifiedName~HandySyncWorkflowCharacterizationTests|FullyQualifiedName~HandySyncErrorReportingTests|FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~MinimalFormTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=inputs-migrated.trx" --results-directory artifacts/issue-86-connection-inputs
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter FullyQualifiedName~HandySyncConnectionInputTests --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=inputs-focused.trx" --results-directory artifacts/issue-86-connection-inputs
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-connection-inputs
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-connection-inputs
git diff --check
```

All test runs passed on their first attempt. The new fixture initially emitted one nullable warning in an assertion; adding an explicit nonnull assertion removed it, and the final build/full suites are clean. Reports remain local under Git-ignored `artifacts/issue-86-connection-inputs/`. No manual mpv or physical-device trial was performed. This completes M4.1 only; remaining connection orchestration/host extraction and later integration tasks remain pending.


## M4.2 — Complete connection coordinator in the session (2026-12-16)

M4.2 began on `bd49bdb` with the preceding M4.1 changes already present in the working tree; those changes were preserved. HandySyncConnectionWorkflow now coordinates the complete connection sequence and failure/disconnect decisions. MainForm.ConnectHandyAsync/DisconnectHandyAsync and both session-to-form workflow delegates are removed. The session constructor receives one Func<string, HandyApiClient> factory, and its internal connection services supply lifecycle/settings/logging interfaces for existing preparation operations. MainForm no longer implements IHandyConnectionHost or stores a separate client factory field.

The workflow reuses the current connectivity/firmware/mode/clock/capability/adoption/installation operations, current-script completion and guarded playback resume. Firmware rejection preserves its specific safe completion status. Expected request/I/O/cancellation failures use existing safe reporting and the same bounded/deferred teardown as explicit disconnect and script replacement failure. Stale-client and lifecycle-canceled completions do not modify or disconnect a newer client. Failure cleanup rechecks identity after diagnostics to handle a logging observer replacing the original connection. The old redundant post-teardown form status write is removed; the session's retained disconnect completion status owns pending/final failure publication.

Direct disconnect and script replacement failure now call session-owned teardown without a form workflow delegate. The existing injected drain timeout and two-second stop budget remain in effect. One device gate, transition gate, client factory, resource owner, pending-request drain and playback generation are retained. MainForm still supplies ordinary safe logging/rendering and the existing playback/settings/shutdown presentation boundaries; these remain their later tasks.

Twelve new [HandySyncConnectionWorkflowTests](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncConnectionWorkflowTests.cs) cases run without MainForm or a form dispatch callback:

- Complete successful connection verifies the selected installation/readiness, 15 clock samples, capability/offset reads and one upload/setup using one captured-key factory call.
- Unsupported/update-required firmware, failed firmware read, mode failure, upload failure and setup failure preserve their safe status, reject readiness and dispose through session cleanup.
- Delayed initial success/failure after a newer client becomes ready cannot alter its state, send commands to it or report an obsolete error.
- Disconnect during retained initial connectivity/setup returns pending, rejects reconnect, retains the client/gate until transport settles, and completes cleanup without stale failure publication.
- A failure-log observer that replaces the client cannot cause failure cleanup to disconnect or overwrite that replacement.

Existing admission and deferred-key tests now block real fake HTTP operations instead of injecting fake workflows. Low-level firmware diagnostics tests call a session operation without passing MainForm as a connection host. Existing form connection/replacement resume-generation, error/privacy, firmware and timeout/deferred teardown regressions remain active.

| Check | Actual result |
| --- | --- |
| Migrated key/input/boundary/error/diagnostic/setup/timeout regressions | 127 passed; 0 failed/skipped; 5 s |
| New headless connection workflow fixture | 12 passed; 0 failed/skipped; 203 ms |
| Final solution build | Passed; 0 warnings, 0 errors; 0.61 s |
| Complete application suite | 486 passed; 0 failed/skipped; 21 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 586 passed; 0 failed/skipped |
| Source audit | No MainForm connection/disconnect workflow methods, IHandyConnectionHost implementation or _connectHandy/_disconnectHandy delegates remain |
| git diff --check / changed local documentation links | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter "FullyQualifiedName~FirstKeyConnectionTests|FullyQualifiedName~HandySyncConnectionInputTests|FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~HandySyncErrorReportingTests|FullyQualifiedName~ScriptDiagnosticsTests|FullyQualifiedName~HandyScriptSetupOrderingTests|FullyQualifiedName~HandyApiTimeoutTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=connection-migrated.trx" --results-directory artifacts/issue-86-connection-workflow
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter FullyQualifiedName~HandySyncConnectionWorkflowTests --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=connection-focused.trx" --results-directory artifacts/issue-86-connection-workflow
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-connection-workflow
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-connection-workflow
git diff --check
```

An initial build reported three compiler diagnostics in the two pending-operation fixtures that still supplied removed workflow delegates. Those fixtures were migrated to real fake HTTP operations; all subsequent test runs and the final solution build passed without retries or hangs. Reports remain local under Git-ignored `artifacts/issue-86-connection-workflow/`. No manual mpv/device trial was performed. This completes M4.2 only; remaining M4 operation/contract audits and later playback/settings/integration tasks remain pending.


## M4.3 - Reuse preparation operations and resource ownership (2026-12-16)

Starting state: `24b3afa` plus the existing staged M4.2 implementation. Those staged changes were preserved. The production path already reused the required operations, so M4.3 adds tests/documentation only, without changing production behavior or resource ownership.

### Production call/ownership audit

| Concern | Reused production path / owner | Verification |
| --- | --- | --- |
| Connection preparation | HandySyncConnectionWorkflow.ConnectAsync calls session.PrepareDeviceAsync | Connectivity, firmware and mode precede clock/adoption/installation in the observed request trace. No second coordinator/preparer was added. |
| Clock sampling | PrepareDeviceAsync calls the existing EstimateClockOffsetAsync, which adopts HandyApiClient.EstimateClockOffsetMsAsync(samples: 15) into session.ClockOffsetMs | Exactly 15 server-time requests occur in order. A fake ten-second server offset is adopted. Replacement and cached completion do not repeat sampling. |
| Capability and value adoption | PrepareDeviceAsync calls ReadAndAdoptDeviceControlsAsync, using existing AcceptOffset/AcceptDeviceStroke/SetSliderSettings and typed health commits | Slider/no-slider/failed-capability cases adopt offset and physical settings, adopt stroke only when supported, preserve local stroke otherwise, update accepted settings, and issue GETs without offset/stroke writes. |
| Script installation | EnsureCurrentScriptInstalledAsync delegates to the existing HandySyncScriptWorkflow.EnsureInstalledAsync | The installed-client/version cache prevents another HTTP request when installation/final readiness completion is repeated. Replacement installs its new revision on the same client. |
| Client factory | One Func<string, HandyApiClient> field in HandySyncSessionController; internal connection services forward to it | One factory call per admitted connection; replacement does not invoke it. Reconnect requests exactly one new client after disposing the old one. Program/default MainForm are composition entry points supplying a factory, not active parallel owners. |
| Device gate | HandySyncSessionController.DeviceCommandGate is shared by preparation, clock, adoption, hosting/upload/setup and teardown | Holding this gate blocks the first connectivity request. Every fake device/hosting request asserts that the session gate is held, including disconnect's stop. It is released on completion. |
| Transition gate and timers | The same controller owns SessionTransitionGate, DevicePollTimer and SyncTimer | Replacement/disconnect/reconnect retain the exact gate/timer objects. No semaphore, timer, HTTP client or client factory was added to either focused workflow. |

Five new cases in [HandySyncConnectionWorkflowTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncConnectionWorkflowTests.cs): three PreparationReusesClockCapabilityAdoptionAndCachedInstallationWithoutWrites variants, PreparationUsesTheSessionDeviceGateForEveryDeviceAndHostingRequest, and ReplacementAndReconnectReuseOneFactoryGateAndTimerOwner. They exercise network-visible calls and state/resource identity rather than substituting fake workflow delegates. Existing initial-read/capability/write, setup-ordering, script-replacement, disconnect/deferred teardown and timeout tests remain active.

| Check | Actual result |
| --- | --- |
| Focused connection/adoption/slider/setup/script/timeout regressions | 133 passed; 0 failed/skipped; 12 s |
| Final solution build | Passed; 0 warnings, 0 errors; 2.19 s |
| Complete application suite | 491 passed; 0 failed/skipped; 20 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 591 passed; 0 failed/skipped |
| Ownership/source audit | One stored factory, device/transition semaphores and timers owned by the controller; workflows call the existing operations and create no parallel resources |
| git diff --check / staged diff check / changed local documentation links | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncConnectionWorkflowTests|FullyQualifiedName~DeviceControlPollingTests|FullyQualifiedName~DeviceSliderControlTests|FullyQualifiedName~HandyScriptSetupOrderingTests|FullyQualifiedName~HandySyncScriptWorkflowTests|FullyQualifiedName~HandyApiTimeoutTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=operation-reuse-final.trx" --results-directory artifacts/issue-86-connection-reuse
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-connection-reuse
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-connection-reuse
git diff --check
git diff --cached --check
```

The initial 17-case connection fixture run passed 14 cases and failed the three new adoption cases at their clock assertion: the fake server used the same clock as the client, legitimately yielding zero offset. The fake adoption responses now carry a known ten-second offset, and the test checks that sampled value rather than assuming a nonzero result from equal clocks. No production fix or assertion removal was needed. The subsequent 133-case regression run and both full suites passed. Reports remain local under Git-ignored `artifacts/issue-86-connection-reuse/`. No manual mpv or physical-device trial was performed. This completes M4.3 only; remaining M4 state/contract/integration tasks stay open.


## M4.4 - Readiness and disconnect facts without presentation authority (2026-12-16)

Starting state: `215618e` plus existing M4.3 working-tree changes, which were preserved. Readiness remains session-derived from current-client preparation and installed selected revision. Disconnect now publishes coherent admission status/readiness invalidation, an explicit IsDisconnectPending flag for retained work, and final cleared pending/readiness/preparation state with availability/status after disposal and gate release.

DisconnectCompletionStatus is externally read-only. The focused connection workflow uses RetainDisconnectFailureStatus, which checks client identity/generation and commits failure status/readiness through the dispatcher; it rechecks identity after publication before cleanup. Client replacement clears an old retained reason. The migrated dispatcher test uses this command instead of a raw property assignment. Neither form writes readiness or disconnect facts or supplies a state-establishing disconnect callback.

Drain/stop/request retention commits pending state and registers deferred cleanup before diagnostic callbacks. Normal disposal/completion runs in finally blocks, and deferred finalization remains active if a reporting callback throws. Hard request timeouts retain underlying transport/client/gate ownership until the request settles. Reporting exceptions still propagate to the caller; they cannot skip cleanup or completion publication. No view delivery, form handle, UI Post callback or message pumping is required to establish these facts. Existing save/close/shutdown presentation boundaries remain M6 work.

Thirteen new [HandySyncConnectionStateTests](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncConnectionStateTests.cs) cases verify:

- Eight combinations of absent/hidden/queued/ended delivery and normal/retained-failure status: readiness commits before view delivery; pending diagnostics see pending facts; commands stay unavailable while retained transport owns the gate; completion restores offline availability and clears the retained reason. Delayed hidden/queued rendering receives the ordered ready/pending/completed snapshots without establishing session state.
- Immediate stop failure, stop-budget timeout and hard request timeout with a throwing reporter: client disposal and final state still complete, while retained transport keeps its gate/client until it settles.
- A throwing drain diagnostic observes pending state and cannot prevent already-registered deferred cleanup.
- Retained failure from an obsolete client or generation cannot overwrite a newer ready snapshot or leak into its subsequent disconnect status.

| Check | Actual result |
| --- | --- |
| Existing dispatch/connection/boundary/polling/timeout regressions after migration | 149 passed; 0 failed/skipped; 12 s |
| Final connection-state fixture | 13 passed; 0 failed/skipped; 427 ms |
| Final solution build | Passed; 0 warnings, 0 errors; 3.30 s |
| Complete application suite | 504 passed; 0 failed/skipped; 22 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 604 passed; 0 failed/skipped |
| State ownership/source audit | No readiness/disconnect fact writers in MainForm/MinimalForm; retained completion status is externally read-only |
| git diff --check / staged diff check / changed local documentation links / changed-file UTF-8 validation | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncDispatchTests|FullyQualifiedName~HandySyncConnectionWorkflowTests|FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~DeviceControlPollingTests|FullyQualifiedName~HandyApiTimeoutTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=disconnect-migrated.trx" --results-directory artifacts/issue-86-connection-state
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter FullyQualifiedName~HandySyncConnectionStateTests --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=connection-state-final.trx" --results-directory artifacts/issue-86-connection-state
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-connection-state
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-connection-state
git diff --check
git diff --cached --check
```

All test runs passed. The initial 12-case state fixture also passed before the hard-request-timeout reporting case was added during the final audit; the final fixture includes all 13 cases. A patch attempt detected mixed UTF-8/Windows-1252 punctuation in changed source/docs; invalid bytes were normalized to UTF-8 without changing their text, and final changed-file encoding validation passes. Reports remain local under Git-ignored `artifacts/issue-86-connection-state/`. No manual mpv/device trial was performed. This completes M4.4 only; the remaining M4 contract audit and final connection verification tasks remain open.


## M4.5 - Remove superseded connection hosts and test adapters (2026-12-17)

Started on `215618e` with the preceding M4.3/M4.4 working-tree changes present. That work was preserved; the repository advanced to `f1c33e4` during this task without agent staging/reset/commit actions. MainForm.ConnectHandyAsync and the connection/disconnect workflow delegates were already absent. The remaining low-level contract audit is now complete:

| Removed boundary / adapter | Replacement or reason |
| --- | --- |
| IHandyConnectionHost and ConnectionServices | The focused workflow takes only the session. Client creation uses its single factory, and preparation/firmware/clock/error operations read session lifecycle and log through the existing session logger directly. |
| Host-bearing connection operation overloads and TestConnectionHost | Operations take explicit input/client values. Tests use session settings/lifecycle/factory/logger dependencies; the failure-order test asserts committed status inside the diagnostic callback. |
| Initial-adoption polling-host parameter | ReadAndAdoptDeviceControlsAsync uses the session's safe logger. Actual polling/temperature host callbacks retain their existing callers. |
| Session-host IsClosing/LifetimeCancellation members | Lifecycle and cancellation are session-owned; these members had no consumers after the connection migration. |
| Session-host Post forwarding | Its one waveform caller now invokes the same SessionController.PostToView registration/captured-session path directly. No dispatch behavior or handle dependency was introduced. |
| Shutdown IsShutdownRequested/SetShutdownStartedState and no-op SetShutdownCompletedState | The first two had no callers; completion returned no state in MainForm. Active pending/failure diagnostics remain. Save/close policy remains at its M6 boundary. |
| Error-test method-name shim for deleted form ConnectHandyAsync | Tests call the real session command directly. The remaining private absolute-seek adapter test belongs to M5. |

IHandySyncSessionHost now contains only composition Settings and Log. Retained polling/disconnect/playback/shutdown contracts have active diagnostics, timing, device-stop or presentation callers; their later migrations remain explicit. No compatibility connection-host wrapper, workflow delegate or additional resource owner was added. Gates, factory, readiness, failure/privacy policy and deferred teardown remain session-owned.

All existing cases were retained; no new implementation-mirroring contract tests or case deletions were needed. Migrated initial-adoption, connection-error, stale firmware, value-health, diagnostics and queued waveform tests exercise the resulting production signatures. Five asynchronous headless value-health cases now use worker-thread execution to avoid inheriting UI synchronization contexts, with their assertions preserved.

| Check | Actual result |
| --- | --- |
| Focused boundary/health/workflow/state/diagnostic/polling/slider/mpv-replacement regressions | 174 passed; 0 failed/skipped; 10 s |
| Final solution build | Passed; 0 warnings, 0 errors; 1.29 s |
| Complete application suite, final test source | 504 passed; 0 failed/skipped; 21 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 604 passed; 0 failed/skipped |
| Source audit | No removed interface/wrapper/fake host, raw lifecycle/dispatch host members, dead shutdown-state callbacks, form connection/disconnect methods/delegates or connection method-name shim remains |
| git diff --check / staged diff check / changed documentation links / changed-file UTF-8 validation | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~HandySyncValueHealthTests|FullyQualifiedName~HandySyncConnectionWorkflowTests|FullyQualifiedName~HandySyncConnectionStateTests|FullyQualifiedName~ScriptDiagnosticsTests|FullyQualifiedName~DeviceControlPollingTests|FullyQualifiedName~DeviceSliderControlTests|FullyQualifiedName~MpvSessionReplacementTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=host-cleanup-final.trx" --results-directory artifacts/issue-86-connection-host-cleanup
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-connection-host-cleanup
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-connection-host-cleanup
git diff --check
git diff --cached --check
```

Intermediate results: an initial build found one remaining explicit session-host Post forwarding caller; it was migrated to the equivalent registered-view dispatcher call. The first combined focused run passed 139 cases before hang diagnostics aborted the existing OffsetWriteCommitsAppliedOrNotConfirmedBeforeReporting case, which inherited a WinForms synchronization context from preceding UI tests. Isolating the five headless async value-health cases on worker threads resolved the stall; the identical 174-case selection then completed normally. A first full application run also passed all 504 cases; it was repeated after removing the final connection method-name test shim and again passed all 504. Reports remain local under Git-ignored `artifacts/issue-86-connection-host-cleanup/`. No manual mpv or physical-device trial was performed. M4.5 is complete; M4.6 remains open.


## M4.6 - Connection regression verification (2026-12-17)

Starting commit: `7c074ad` (`Refactor HandySync connection workflow and session controller`), with a clean working tree. No production behavior changes were needed. Added three cases to [HandySyncConnectionWorkflowTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncConnectionWorkflowTests.cs); existing regressions cover the remaining requirements.

| Requirement | Executed evidence |
| --- | --- |
| Attach/connect independence | New `AttachmentAndDeviceConnectionHaveIndependentLifetimes` cases attach before connection, after a ready connection, and while the connectivity request holds the device gate. The connecting case completes attachment before releasing HTTP work. Each uses a real local named pipe with a player test double and no form/view, verifies one factory call/upload/setup and 15 clock samples, and verifies Handy disconnect preserves the same attached mpv session and playback-command availability. Device-independent detach then clears attachment. |
| No-slider / unsupported controls | `PreparationReusesClockCapabilityAdoptionAndCachedInstallationWithoutWrites` exercises slider present, absent and failed capability discovery, including stroke health/availability, preserved local stroke values, physical metadata and accepted device offset. `CompleteConnectionAndFailureCleanupRunWithoutAForm` covers unsupported firmware, update-required and unverifiable firmware, with teardown before mode/upload. `MissingInvalidOrZeroSliderCapabilitySuppressesStrokeOperations` and `FailedCapabilityReadDisablesStrokeWhileOptionalSettingFailuresLeaveOtherControlsUsable` cover control-specific suppression. |
| Adoption without writes | Preparation checks the exact HTTP sequence and GET-only offset/stroke adoption; repeated installation/completion issues no requests. `ConnectAdoptsDeviceValuesWithoutWritingSavedValuesBack` and `UnopposedPollAdoptsExternalValuesWithoutIssuingWrites` retain form wiring and polling coverage. |
| Stale connection completion | `StaleConnectionSuccessOrFailureCannotChangeANewerReadyClient` covers both successful and failed old responses, preserving the newer client/readiness/status with no requests to that client. `FailureLogObserverCannotCauseCleanupOfAReplacementConnection` covers replacement during failure reporting. |
| Disconnect while connecting / deferred teardown blocks reconnect | `DisconnectDuringConnectionRetainsTransportAndBlocksReconnectUntilCleanup` covers cancellation-ignoring connectivity and script-setup requests. Disconnect retains the client/gate until transport settles, rejects reconnect without invoking the factory, then releases resources and restores availability. `SessionPublishesReadyPendingAndCompletedFactsWithoutViewDelivery` covers absent/hidden/queued/ended view delivery. Stop-budget and hard-request-timeout regressions in DeviceControlPollingTests retain gate ownership until actual transport completion. |

Related fixtures: [DeviceControlPollingTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/DeviceControlPollingTests.cs), [DeviceSliderControlTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/DeviceSliderControlTests.cs), [HandySyncConnectionStateTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncConnectionStateTests.cs).

| Check | Actual result |
| --- | --- |
| Focused connection/workflow/state/input/polling/slider/health/session-boundary/script-ordering/minimal-form regressions | 181 passed; 0 failed/skipped; 14 s |
| Solution build | Passed; 0 warnings, 0 errors; 1.63 s |
| Complete application suite | 507 passed; 0 failed/skipped; 20 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 607 passed; 0 failed/skipped |
| Working/staged diff whitespace, changed documentation links and UTF-8 | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncConnectionWorkflowTests|FullyQualifiedName~HandySyncConnectionStateTests|FullyQualifiedName~HandySyncConnectionInputTests|FullyQualifiedName~DeviceControlPollingTests|FullyQualifiedName~DeviceSliderControlTests|FullyQualifiedName~HandySyncValueHealthTests|FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~HandyScriptSetupOrderingTests|FullyQualifiedName~MinimalFormTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m4-6-focused.trx" --results-directory artifacts/issue-86-connection-verification
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-connection-verification
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-connection-verification
git diff --check
git diff --cached --check
```

All runs passed on their first attempt. Reports remain local under Git-ignored `artifacts/issue-86-connection-verification/`. These are automated HTTP and named-pipe test doubles; no real mpv or physical Handy trial was performed. M4 is complete; M5-M7 remain pending.


## M5.1 - Session-owned playback workflow (2026-12-17)

Starting commit: `7add12c` (`feat: Add M4 code/test update review; confirm no regressions and validate solution build`), with a clean working tree.

The production waveform action now calls `SeekVideoAbsoluteAsync(seconds)`. The session owns transport/lifecycle admission, the captured player, IPC cancellation and fixed safe seek diagnostics. A delayed failed seek cannot log against a replacement player or a closing session. The private form seek workflow and its unused lifetime-token forwarding property are removed. Relative seeking retains its existing command and admission behavior.

Detach now performs its device-stop operation directly through the session's existing device gate. It retains lifetime-aware gate admission, a current-client recheck after waiting, non-cancelable admitted stop, and retained-request-aware gate release. Existing script restoration follows the stop through the M3 workflow. Play, seek-resync and periodic synchronization calculate milliseconds and server timestamps from session-owned mpv observations and clock offset, preserving device-side HSTP offset semantics.

Duration and disconnect events are wired directly to session handlers. Duration rejects obsolete/closing players; disconnect posts through the session dispatcher and rechecks the originating player before detaching. The captured presentation host is used directly for automatic detach, so event handling also works without a registered MainForm. Removed host lifecycle, stop, clock and event-forwarding members from IHandyPlaybackHost, MainForm and all four test adapters. The remaining contract has only position/duration presentation and logging. MainForm retains waveform drawing and UI delivery through the registered-view dispatcher with its captured-player guard; later M5 work covers that presentation boundary and the remaining host cleanup. Permanent [architecture](../../HandySync/ARCHITECTURE.md) is updated.

| Requirement | Executed evidence |
| --- | --- |
| Absolute seeking and direct mpv event handling | New `SessionHandlesPlayerEventsSeeksClockAndDisconnectWithoutAForm` uses a real local named pipe with an IPC player double, no form/view. It verifies observed position/duration without a Handy, the exact absolute+exact seek command, speed/pause event handling, and automatic device stop/detach when the pipe closes. |
| Session-owned time calculations | The same case verifies 12.345 seconds becomes 12345 milliseconds in both HSSP play and synctime requests, with server_time bounded by UTC plus the session's 7000 ms clock offset. |
| Late seek failures and privacy | Three new `DelayedAbsoluteSeekFailureIsReportedOnlyForTheCurrentLivePlayer` cases queue an IPC write, then retain/replace/close the player before failure. Only the current live player logs the fixed message. Existing `FailedMpvSeekLogsFixedMessageWithoutPipePath` cases now call the session command directly and retain connected-write/disconnected-pipe privacy coverage. |
| Session stop before restoration and lifecycle safety | Existing detach restoration cases now assert the actual stop request precedes installation/later playback. The complete DeviceControlPollingTests fixture covers queued-detach shutdown cancellation, cancellation-ignoring stop, hard request timeouts, stop-before-dispose and retained gate ownership. Existing stale restoration, script-ordering and queued pause/rate checks pass. |
| Queued stale presentation and shared views | Migrated `HandySync_DropsQueuedNotificationsAfterSessionReplacement` calls session duration/disconnect handlers directly. Existing waveform, speed-command and MinimalForm tests retain rendering, stale-event and one-player input coverage. |

New fixture: [HandySyncPlaybackWorkflowTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncPlaybackWorkflowTests.cs). Migrated/strengthened fixtures include [HandySyncSessionBoundaryTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncSessionBoundaryTests.cs), [HandySyncErrorReportingTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncErrorReportingTests.cs), and [MpvSessionReplacementTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/MpvSessionReplacementTests.cs).

| Check | Actual result |
| --- | --- |
| Existing playback-focused regressions after migration | 179 passed; 0 failed/skipped; 13 s |
| New workflow and strengthened session-boundary cases, final harness | 39 passed; 0 failed/skipped; 418 ms |
| Combined final playback/workflow/boundary/privacy/stale-event/polling/connection/script-ordering/speed/minimal-form selection | 183 passed; 0 failed/skipped; 13 s |
| Solution build | Passed; 0 warnings, 0 errors; 2.21 s; final build after removing the unused form token property also passed, 2.66 s |
| Complete application suite | 511 passed; 0 failed/skipped; 22 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 611 passed; 0 failed/skipped |
| Source audit / working and staged whitespace / changed documentation links / changed-file UTF-8 | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncPlaybackWorkflowTests|FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~HandySyncScriptSafetyTests|FullyQualifiedName~HandySyncErrorReportingTests|FullyQualifiedName~MpvSessionReplacementTests|FullyQualifiedName~DeviceControlPollingTests|FullyQualifiedName~HandySyncConnectionWorkflowTests|FullyQualifiedName~HandyScriptSetupOrderingTests|FullyQualifiedName~PlaybackSpeedCommandTests|FullyQualifiedName~MinimalFormTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m5-1-focused-final.trx" --results-directory artifacts/issue-86-playback-workflow
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-playback-workflow
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-playback-workflow
dotnet build src/ScriptSyncPilot.slnx --no-restore -m:1 --verbosity minimal
git diff --check
git diff --cached --check
```

Intermediate test-harness results: the initial new IPC case timed out awaiting attachment before draining the fake player's command pipe; the next attempt hung at the same ordering problem for seek and was stopped by 30-second hang diagnostics. The final harness drains IPC writes concurrently and uses an STA message pump for session timers. A subsequent run exposed double disposal of a leave-open writer after its pipe closed; giving the writer pipe ownership fixed cleanup. These harness corrections required no production workaround. The final 39-case and 183-case selections and both full suites passed. Reports remain local under Git-ignored `artifacts/issue-86-playback-workflow/`.

No real mpv or physical Handy trial was performed. M5.1 is complete; M5.2-M5.5 and M6-M7 remain pending.


## M5.2 - Polling/write commits and snapshot rendering (2026-12-17)

Starting commit: `3fc14bb` (`Refactor HandySync session management and playback workflow`), with a clean working tree.

Audit confirmed that M2 already moved accepted offset/stroke values, in-memory device preferences, value health, physical bounds and temperature into session commits and snapshots. Debounced write completion/failure commits these facts before diagnostics. Both forms render snapshot values with silent control setters; their input handlers translate user changes into session commands. No polling/write form mutation callback remained to migrate.

Removed the residual diagnostic-only IHandyDevicePollHost and its MainForm/test implementations. PollDeviceValuesAsync() and UpdateTemperatureAsync(client) now use session dependencies directly. The session constructor wires DevicePollTimer.Tick once; MainForm activation remains only an explicit refresh input. First-failure streak suppression and temperature-transition messages keep their existing behavior. Poll admission captures the client and busy state through the dispatcher. Failure counters, pending recovery flags, affected health and temperature unavailability now commit together under current-client/lifecycle checks before diagnostic reporting. Existing gate ownership, adjustment/edit-version guards, debounce and cancellation behavior are retained.

| Requirement | Executed evidence |
| --- | --- |
| Polling works without presentation and commits health before reporting | Six new `PollFailureAndRecoveryCommitWithoutPresentation` cases cover offset, stroke and temperature failures with no view or queued snapshot delivery. They verify first-failure-only logging, failure counters, unknown/temperature-unavailable state, unchanged-value recovery, committed preferences, released gate/busy state and GET-only behavior after draining presentation. |
| Write confirmation/failure precedes rendering | Two new `StrokeWriteCommitsConfirmationAndPhysicalBoundsBeforeQueuedRendering` cases verify accepted values/preferences, Applied or NotConfirmed health and success-only physical bounds inside diagnostics before any snapshot is delivered. Draining queued snapshots performs no extra write. Existing offset confirmation/failure cases retain the corresponding coverage. |
| Timer workflow belongs to session | New `SessionPollTimerRunsWithoutAFormOrRegisteredView` starts the real session timer with an STA message pump and fake HTTP only. It adopts the remote offset/preferences/health without a form, view registration or external tick wiring. |
| Both forms only render polled values | Two new `PolledValuesRenderInBothFormsWithoutSchedulingWrites` cases keep the main or minimal view active, invoke the hostless poll command, and verify both surfaces display accepted offset/stroke snapshots. Edit versions stay zero, no pending write source is created and no device writes occur. |
| Preserve existing ordering/health/control behavior | Migrated DeviceControlPollingTests, HandySyncAdjustmentTests and HandySyncValueHealthTests retain stale-client rejection, overlap/busy-gate handling, adjustment cleanup, pending unknown recovery, debounce/cancellation, unsupported/no-slider behavior, temperature policy, external adoption and write-failure coverage. Existing MinimalForm/device-slider cases retain shared-session input/render wiring. |

New and strengthened coverage is in [HandySyncValueHealthTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncValueHealthTests.cs) and [MinimalFormTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/MinimalFormTests.cs). The [inventory](INVENTORY.md) and permanent [architecture](../../HandySync/ARCHITECTURE.md) describe the resulting boundary. Playback presentation and close/settings responsibilities remain under the later M5/M6 tasks.

| Check | Actual result |
| --- | --- |
| Final polling/adjustment/health/device-slider/minimal-form selection | 134 passed; 0 failed/skipped; 14 s |
| Solution build | Passed; 0 warnings, 0 errors; 1.41 s |
| Complete application suite | 522 passed; 0 failed/skipped; 23 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 622 passed; 0 failed/skipped |
| Removed-host/signature/timer ownership audit, working/staged whitespace, changed documentation links and UTF-8 | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncValueHealthTests|FullyQualifiedName~HandySyncAdjustmentTests|FullyQualifiedName~DeviceControlPollingTests|FullyQualifiedName~DeviceSliderControlTests|FullyQualifiedName~MinimalFormTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m5-2-focused-final.trx" --results-directory artifacts/issue-86-polling-snapshots
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-polling-snapshots
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-polling-snapshots
git diff --check
git diff --cached --check
```

Intermediate results: the first combined selection passed 76 cases before hang diagnostics stopped the existing `PollUsesAdjustmentNotificationsThatArriveWhileTheReadIsPending` case after it inherited a WinForms synchronization context from preceding UI tests. The four headless async adjustment methods now run on worker threads, preserving all cases/assertions and their unexpected-poll-failure assertion through the shared logger. The same selection then passed 132 cases; adding the two explicit both-form polling/rendering cases produced the final 134-case pass. Both complete suites passed on their first run. Reports remain local under Git-ignored `artifacts/issue-86-polling-snapshots/`.

No real mpv or physical Handy trial was performed. M5.2 is complete; M5.3-M5.5 and M6-M7 remain pending.


## M5.3 - Remove migrated playback hosts and compatibility paths (2026-12-17)

Starting commit: `3fc14bb` (`Refactor HandySync session management and playback workflow`), with the verified M5.2 changes already present in the working tree. Those changes are retained.

Deleted IHandyPlaybackHost, its form/fake implementations, playback-host registration and all host-bearing playback signatures/forwarding overloads. Commands, notifications, setup resumes and error/context checks use the session's shared dependencies directly. Shutdown no longer accepts a playback host solely to clear the waveform. SyncTimer is wired once in the session constructor instead of waiting for form registration. All playback diagnostics use the existing session logger.

PlaybackPositionSeconds and PlaybackDurationSeconds are immutable snapshot facts. Session commits reject obsolete/closing players before changing them; replacing/detaching a player resets them. MainForm renders them through its existing registration/revision channel. The old PostToView/UpdatePlaybackView callback bridge is removed. MainForm applies playhead changes only when the observed position changes, preserving local seek-cursor presentation on status/slider snapshots and the existing waveform-reset behavior. Drawing and this rendering detail remain in the view.

Made write schedulers private and migrated direct tests to SetOffset/SetStrokeRange. Removed the unused pause-observation argument and test-only detach stop bypass, plus duplicate attachment-clear calls and an unused transport local. There is one _playbackCommandGeneration declaration, shared by seek-resync, play/stop, sync and guarded setup resumes. The distinct _playbackTransitionGeneration only protects attach/detach; script-load generation protects parsing/selection. Neither form has a playback implementation or command counter.

IHandySyncSessionHost still supplies composition Settings/Log. IHandyDisconnectHost and IHandyShutdownHost retain active diagnostics and error-order tests; settings/close/diagnostic composition remains M6 work. Their remaining callbacks do not establish playback/device state. The [inventory](INVENTORY.md) and permanent [architecture](../../HandySync/ARCHITECTURE.md) document the resulting boundary.

| Verification | Executed evidence |
| --- | --- |
| Playback facts commit independently of presentation and reject replaced players | Two new `PlaybackSnapshotsCommitBeforeDeliveryAndRejectReplacedPlayerObservations` cases verify position/duration before any queued delivery, strict snapshot revision order, reset on replacement, stale observation rejection and deferred stale disconnect rejection. |
| Hostless periodic synchronization | New `SessionSyncTimerUsesTheSharedPlaybackPathWithoutAHostOrView` exercises the real session timer without a form/view or playback-host registration and verifies the HSSP synctime request, milliseconds and released gate. |
| Existing workflow/lifecycle/ordering/privacy coverage | Migrated all production and test callers to hostless signatures. Existing real named-pipe, unsupported-rate, late timeout/failure, script-replacement resume, detach restoration, pending stop/shutdown, both-form and shortcut cases pass. Stale restoration tests compare logs before/after completion now that diagnostics share one logger. |
| Snapshot registration and rendering | Registration replacement/disposal tests retain their snapshot assertions; obsolete callback-bridge assertions are removed. Existing waveform tests verify unchanged observations do not reset local cursors, and existing player-replacement tests verify stale queued events cannot overwrite current rendering. |

New coverage is in [HandySyncDispatchTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncDispatchTests.cs) and [HandySyncPlaybackWorkflowTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncPlaybackWorkflowTests.cs).

| Check | Actual result |
| --- | --- |
| Final focused dispatch/playback/boundary/script-safety/waveform/privacy/stale-event/polling/slider/connection/input/ordering/speed/minimal/timeout selection | 265 passed; 0 failed/skipped; 16 s |
| Final solution build | Passed; 0 warnings, 0 errors; 0.59 s |
| Complete application suite, final rendering | 525 passed; 0 failed/skipped; 22 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 625 passed; 0 failed/skipped |
| Removed-host/overload/callback/counter/timer audit; working/staged whitespace; changed documentation links and UTF-8 | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncDispatchTests|FullyQualifiedName~HandySyncPlaybackWorkflowTests|FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~HandySyncScriptSafetyTests|FullyQualifiedName~HandySyncWaveformSnapshotTests|FullyQualifiedName~HandySyncErrorReportingTests|FullyQualifiedName~MpvSessionReplacementTests|FullyQualifiedName~DeviceControlPollingTests|FullyQualifiedName~DeviceSliderControlTests|FullyQualifiedName~HandySyncConnectionWorkflowTests|FullyQualifiedName~HandySyncConnectionInputTests|FullyQualifiedName~HandyScriptSetupOrderingTests|FullyQualifiedName~PlaybackSpeedCommandTests|FullyQualifiedName~MinimalFormTests|FullyQualifiedName~HandyApiTimeoutTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m5-3-focused-final.trx" --results-directory artifacts/issue-86-playback-host-removal
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-playback-host-removal
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-playback-host-removal
git diff --check
git diff --cached --check
```

Intermediate results: the first focused run passed 238 cases and failed two stale-restoration assertions that assumed the removed playback host had a separate logger. Comparing the shared log before/after stale completion preserves the intended rejection check. The expanded 260-case selection then passed. The first full application run passed 524 cases and exposed a waveform regression: unrelated snapshots reset a local cursor because the same observed position was reapplied. Rendering only changed observations fixed it; the final 265-case selection and all 525 application tests passed. Common passed on its first run; its code did not change. Reports remain local under Git-ignored `artifacts/issue-86-playback-host-removal/`.

No real mpv or physical Handy trial was performed. M5.3 is complete; M5.4-M5.5 and M6-M7 remain pending.


## M5.4 - Transition/device gate ownership audit (2026-12-18)

Starting commit: `83c608a` (`Refactor tests to remove host parameter from PollDeviceValuesAsync and related methods`), with a clean working tree. The complete source-path ownership map, lock order, retained-request reasoning and finding are in [GATE-AUDIT.md](GATE-AUDIT.md).

Audited all four transition and fifteen device acquisition sites in the session/script workflow and the request-drain contract in HandyApiClient. There is one session owner per semaphore, no production device-to-transition nested acquisition, no release on unsuccessful acquisition, and explicit ownership transfer for retained HTTP work and deferred disconnect. Final disposal acquires transition then device and disposes them only after ownership drains; diagnostic callbacks and view delivery do not own release.

Found and fixed queued transition admission: attach/detach previously entered their body unconditionally after the transition wait. They now recheck closing/cancellation after acquiring the permit, before creating/clearing a player; attach also rejects an obsolete transition generation before opening IPC. Rejected work still reaches its finally to release the acquired permit and clear admission. The uncanceled ordered wait and bounded/deferred shutdown policy are retained.

[HandySyncGateOwnershipTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncGateOwnershipTests.cs) adds thirteen cases:

- Queued attach/detach after lifecycle cancellation leave player creation/disposal to shutdown, without post-close status/log changes, and release their transition permits.
- A queued attach superseded by detach completes without opening IPC or leaving either gate owned.
- Nine device-wait paths (preparation connectivity, firmware, clock sampling, initial adoption, script installation, seek-resync, periodic sync, pause/play and detach stop) cancel while another operation owns the permit. Each completes/cancels without HTTP or releasing that owner's permit; detach also releases its own transition permit.
- Final disposal remains pending behind both held gates, retains the client, and completes client disposal only after both permits are handed over, with no form/view or message pumping.

The focused run also retains existing busy/overlapping polls, debounce/write cancellation, caller-canceled installation waits, stale work, failed diagnostics, repeated disconnect, drain/stop/hard-request timeout, cancellation-ignoring transport, deferred reconnect blocking, shutdown cancellation, stop-before-dispose and cleanup-after-UI-disposal regressions. The permanent [architecture](../../HandySync/ARCHITECTURE.md) and [inventory](INVENTORY.md) are updated.

| Check | Actual result |
| --- | --- |
| Final ownership/polling/timeout/disconnect-state/connection/boundary/script-workflow/input selection | 187 passed; 0 failed/skipped; 13 s |
| Solution build | Passed; 0 warnings, 0 errors; 3.27 s |
| Complete application suite | 538 passed; 0 failed/skipped; 23 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 638 passed; 0 failed/skipped |
| Gate-source ownership/count audit, working/staged whitespace, changed documentation links and UTF-8 | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncGateOwnershipTests|FullyQualifiedName~DeviceControlPollingTests|FullyQualifiedName~HandyApiTimeoutTests|FullyQualifiedName~HandySyncConnectionStateTests|FullyQualifiedName~HandySyncConnectionWorkflowTests|FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~HandySyncScriptWorkflowTests|FullyQualifiedName~HandySyncConnectionInputTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m5-4-focused-final.trx" --results-directory artifacts/issue-86-gate-audit
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-gate-audit
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-gate-audit
git diff --check
git diff --cached --check
```

All runs passed on their first attempt. The initial focused run passed 186 cases; adding the superseded-attach case produced the final 187-case pass. Reports remain local under Git-ignored `artifacts/issue-86-gate-audit/`. Automated transport/ownership tests do not imply a real mpv or physical Handy trial. M5.4 is complete; M5.5 and M6-M7 remain pending.


## M5.5 - Playback/device boundary regression verification (2026-12-18)

Starting commit: `d6756f1` (`feat: Complete HandySync session extraction with gate ownership audit and lifecycle checks`), with a clean working tree. No production changes were needed. Added six headless [HandySyncWriteOrderingTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncWriteOrderingTests.cs) cases to fill symmetric offset/stroke ordering coverage; all existing regression cases are retained.

| Requirement | Executed evidence |
| --- | --- |
| Queued seek/sync pause/rate rechecks | Ten `QueuedControllerPlaybackRechecksPauseAndSpeedAfterAcquiringDeviceGate` cases queue behind a held device gate at playing/1x, then change pause/rate before release. Paused, 0.5x, 2x and unknown speed suppress requests and success diagnostics; unchanged playing/1x sends the correct play or synctime request. PlaybackSpeedCommandTests retain rate-stop/resume behavior. |
| Detach installation readiness | Five `DetachRestoresTheSelectedScriptAndOnlyThenEstablishesReadiness` cases exercise upload/setup failure, stale version, wrong installed client and already-installed success. They assert session stop precedes restoration, only the selected installed version establishes readiness, and later playback cannot start an invalid script. Delayed detach restoration cases preserve a newer ready client's installation/status and reject stale diagnostics. |
| Stale callbacks/failures and shared command ordering | DeviceControlPollingTests cover queued seek/play/sync from replaced players, replacement position for the first sync, stale successful completions and a failed old command after a newer sync. HandyApiTimeoutTests cover stale seek/play/sync timeout after player or client replacement and silent lifecycle cancellation. HandySyncScriptSafetyTests and HandyScriptSetupOrderingTests cover retained client/revision, canceled or obsolete setup, and failed setup resumes after newer script/seek/sync work. Dispatch/player-replacement tests retain ordered snapshots and stale queued presentation rejection. |
| Write debounce/cancellation | Six new `LatestWriteOwnsValuesHealthAndConfirmation` cases run offset and stroke through rapid debounce, late successful canceled transport and late failed canceled transport. They verify only the latest value is confirmed, accepted values/preferences stay latest, health stays Pending until the latest response, old completion/failure is silent, requests never overlap and the gate is released. Existing tests retain stroke in-flight follow-up, disconnect cancellation/rejection, firmware rechecks after waiting, failure health and shutdown cancellation. |
| Pending poll display recovery | `UnchangedPollRecoverySurvivesSuccessfulReadsDuringEitherViewDrag` covers both endpoints and either registered view: successful unchanged reads reset failure streaks but preserve unknown display during adjustment, a new failure restarts at one, and ending adjustment permits Applied recovery without writes. Value-health tests repeat recovery with absent/queued presentation and initial-read failures; adjustment tests cover hidden/unregistered/capture-loss cleanup and read/adjustment races. Both-form polling tests verify silent snapshot rendering. |
| Lifecycle/ownership after extraction | All HandySyncGateOwnershipTests and the relevant timeout/deferred teardown cases pass, retaining the [M5.4 audit](GATE-AUDIT.md). Compact/full view playback and device cases retain one shared session/client/timer path. |

Principal fixtures: [HandySyncSessionBoundaryTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncSessionBoundaryTests.cs), [DeviceControlPollingTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/DeviceControlPollingTests.cs), [HandySyncScriptSafetyTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncScriptSafetyTests.cs), [HandyApiTimeoutTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandyApiTimeoutTests.cs), [HandySyncValueHealthTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncValueHealthTests.cs), [HandySyncAdjustmentTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncAdjustmentTests.cs).

| Check | Actual result |
| --- | --- |
| Focused playback/boundary/script-ordering/write/polling/slider/adjustment/health/timeout/dispatch/stale-player/gate/speed/minimal regressions | 277 passed; 0 failed/skipped; 20 s |
| Solution build | Passed; 0 warnings, 0 errors; 1.71 s |
| Complete application suite | 544 passed; 0 failed/skipped; 24 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 644 passed; 0 failed/skipped |
| Working/staged whitespace, changed documentation links and changed-file UTF-8 | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncWriteOrderingTests|FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~HandySyncScriptSafetyTests|FullyQualifiedName~HandyScriptSetupOrderingTests|FullyQualifiedName~DeviceControlPollingTests|FullyQualifiedName~DeviceSliderControlTests|FullyQualifiedName~HandySyncAdjustmentTests|FullyQualifiedName~HandySyncValueHealthTests|FullyQualifiedName~HandyApiTimeoutTests|FullyQualifiedName~HandySyncDispatchTests|FullyQualifiedName~MpvSessionReplacementTests|FullyQualifiedName~HandySyncPlaybackWorkflowTests|FullyQualifiedName~HandySyncGateOwnershipTests|FullyQualifiedName~PlaybackSpeedCommandTests|FullyQualifiedName~MinimalFormTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m5-5-focused.trx" --results-directory artifacts/issue-86-playback-verification
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-playback-verification
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-playback-verification
git diff --check
git diff --cached --check
```

All runs passed on their first attempt. Reports remain local under Git-ignored `artifacts/issue-86-playback-verification/`. Existing permanent architecture remains accurate; this task adds verification rather than behavior. No real mpv or physical Handy trial was performed. M5 is complete; M6 settings/close/composition extraction and M7 integration/manual trial remain pending.


## M6.1 - Explicit UI preferences and settings persistence adapter (2026-12-18)

Starting commit: `5166e42` (`Updated dev\active\complete-handysync-session-extraction\REVIEW.md with the M5 review. No actionable regressions found; build and all 644 tests passed.`), with a clean working tree.

Added [HandySyncSettingsPersistence.cs](../../../src/ScriptSyncPilot.HandySync/HandySyncSettingsPersistence.cs). HandySyncUiPreferences captures optional compact-window coordinates and waveform color/scale/manual range choices. Credentials and the pipe remain separate explicit inputs, absent from the preferences record and session snapshots. The adapter prepares the existing AppSettings model from those inputs and one immutable accepted session snapshot, then invokes the original injected writer without inspecting controls.

MainForm now gathers preferences at the persistence boundary and no longer assigns settings fields during close, compact-window movement or color-dialog acceptance. The window/control retain current UI choices; unopened compact geometry falls back to saved optional coordinates. Session values supply accepted script path and device values even if rendered controls are stale. Without an accepted replacement, the previous saved script path is retained.

The original settings instance, protector, key collection/IDs/labels, nonselected entries, load/reentry metadata, serializer and atomic file-write policy are retained. Preparation updates the in-memory model before a save attempt, preserving the characterized failed-save behavior and allowing fresh inputs on retry. Prepare performs no disk write. The form still handles startup-load-error skip policy, save-error presentation/retry, close admission and shutdown ordering; these remain the subsequent M6 tasks. Permanent [architecture](../../HandySync/ARCHITECTURE.md), [design](DESIGN.md) and [inventory](INVENTORY.md) are updated.

| Requirement | Executed evidence |
| --- | --- |
| Explicit inputs combined with accepted session state | Two new `AdapterCombinesExplicitInputsAndAcceptedStateWithoutReplacingProtectedSettings` cases verify selected versus retained missing script path, device values, explicit untrimmed key/pipe inputs and all UI preferences. Prepare does not invoke the writer or key protection; Save round-trips the existing serializer and protected-entry metadata without replacing the model. |
| Save failure and fresh-input retry | New `FailedSaveRetainsPreparedValuesAndRetryUsesFreshInputs` preserves the first prepared in-memory values, propagates the existing SettingsException and verifies the next preparation/save uses fresh preferences/key/pipe/session values. Existing failure/characterization cases retain live clients/timers and retry/stop ordering. |
| Capture current UI while presentation is delayed | Two new `FormGathersPreferencesAndSavesSessionValuesBeforeQueuedRendering` cases keep the full or minimal form active with undelivered snapshots, so path/slider controls remain stale. The close path saves accepted session values, current edited key/pipe, waveform choices and compact position. Movement/color choices remain UI-owned until preparation; the controlled save failure leaves the form/session alive. |
| Optional geometry and compatibility | New `UnopenedCompactViewRetainsSavedPosition` preserves saved coordinates when the view was never created. Existing compact tests retain switch/reload/clamping behavior. Existing settings protection, collection, failure-preservation, workflow-characterization and dispatch cases pass, including unreadable-file skip protection and invalid saved-script retention. |

New coverage: [HandySyncSettingsPersistenceTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncSettingsPersistenceTests.cs), six cases. No existing test was removed or weakened.

| Check | Actual result |
| --- | --- |
| Final persistence/workflow-characterization/failure/protection/key-collection/minimal/dispatch/settings-characterization/first-key selection | 110 passed; 0 failed/skipped; 5 s |
| Solution build | Passed; 0 warnings, 0 errors; 2.34 s |
| Complete application suite | 550 passed; 0 failed/skipped; 25 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 650 passed; 0 failed/skipped |
| No form settings-field assignments or stored save delegate; adapter has no control reads; working/staged whitespace, changed documentation links and UTF-8 | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncSettingsPersistenceTests|FullyQualifiedName~HandySyncWorkflowCharacterizationTests|FullyQualifiedName~SettingsFailurePreservationTests|FullyQualifiedName~ProtectedSettingsTests|FullyQualifiedName~ConnectionKeyCollectionTests|FullyQualifiedName~MinimalFormTests|FullyQualifiedName~HandySyncDispatchTests|FullyQualifiedName~HandySettingsCharacterizationTests|FullyQualifiedName~FirstKeyConnectionTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m6-1-focused-final.trx" --results-directory artifacts/issue-86-settings-preferences
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-settings-preferences
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-settings-preferences
git diff --check
git diff --cached --check
```

Intermediate results: the first focused run passed 108 cases and failed the two new round-trip cases because they compared reference identity of deserialized ProtectedConnectionKey objects. Comparing persisted label/version/ciphertext fields (with IDs and decrypted secondary key independently asserted) corrected that test assumption. The final 110-case selection and both full suites passed. Reports remain local under Git-ignored `artifacts/issue-86-settings-preferences/`. No manual player/device trial was performed. M6.1 is complete; M6.2-M6.6 and M7 remain pending.


## M6.2 - Session-owned save/retry and close admission (2026-12-18)

Baseline: `d102b41` (`Added explicit UI preferences and a persistence adapter that combines them with accepted session values`). M6.1 was initially present as working-tree changes on `5166e42` and was committed during this task; those changes were preserved.

RequestCloseAsync now owns its injected persistence adapter and startup save permission, reserves an active close attempt through the session dispatcher, and publishes closing availability before preparing/saving settings. It does not stop timers or cancel lifetime before a successful save or permitted skip. Duplicate/concurrent/reentrant attempts return AlreadyRequested without preparing new inputs or saving again. On SettingsException it restores closing availability and the existing safe status before returning SettingsError. The active-attempt guard remains held through rollback notifications, then clears before error presentation can pump a genuine retry.

Successful save or the unreadable-startup skip policy enters the private idempotent shutdown engine with the existing transition/drain/stop budgets and retained/deferred cleanup. Final close permission is session-owned and read-only to views. Shutdown/reporting failure still returns permission for the final window close, preserving the old form workflow's completion policy. MainForm now only captures explicit inputs, presents a returned settings error, and performs Close for a permitted result; its writable closing aliases, save/retry policy, adapter field and direct shutdown invocation are removed.

Deleted IHandyShutdownHost and removed MainForm's disconnect/shutdown diagnostic implementations. Those diagnostics use the shared session logger; IHandyDisconnectHost retains its active low-level teardown/test callers for the later contract audit. No timer, gate, client or cancellation owner was duplicated. Permanent [architecture](../../HandySync/ARCHITECTURE.md), [design](DESIGN.md) and [inventory](INVENTORY.md) are updated. M6.3-M6.6 preservation/composition/final-cleanup verification remain explicit subsequent tasks.

| Requirement | Executed evidence |
| --- | --- |
| Save failure leaves session alive and retryable | New `FailedSaveRestoresAdmissionBeforeReturningAndRetryUsesFreshInputs` verifies error/status/availability before returning, live client/readiness and uncanceled lifetime, no stop on failure, then fresh preferences/key/pipe/session values and one stop on successful retry. Existing form characterization verifies live timers and error presentation pumping after rollback. |
| Reject duplicate/reentrant attempts | Two `ReentrantCloseCannotPrepareOrSaveAnotherAttempt` cases cover save and rollback notifications. `ConcurrentCloseWhileSavingRejectsNewInputsWithoutAnotherSave` covers another thread while the writer is blocked. Each verifies one save and unchanged accepted input values. |
| Save before shutdown and one final stop | `SavePrecedesStopAndPendingStopRejectsDuplicateClose` verifies closing availability before save, uncanceled lifetime during save, save-before-stop, rejection while stop holds the gate, one client disposal/release, and terminal idempotency without resaving. |
| Preserve startup skip policy | `UnreadableStartupSkipsWriterAndStillClosesThroughSession` forbids the writer, retains preparation of current in-memory values, checks the existing safe skip diagnostic and permits shutdown. Existing file/protection and form-failure regressions pass. |
| Final close on cleanup/reporting failure | `CleanupAndDiagnosticFailureStillPermitFinalWindowClose` exercises a failed device stop and throwing diagnostic logger; the client/gate still finalize and the returned result/session permission allow window closure. |
| Form/minimal/lifecycle compatibility | Existing persistence, settings failure/protection, workflow characterization, compact mode/shutdown, polling, HTTP timeout, queued transition and gate-ownership cases pass. The poll admission test now targets session closing state instead of writing the removed form setter through reflection. |

New fixture: [HandySyncCloseCommandTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncCloseCommandTests.cs), seven cases. Close result: [HandySyncCloseResult.cs](../../../src/ScriptSyncPilot.HandySync/HandySyncCloseResult.cs).

| Check | Actual result |
| --- | --- |
| Final close/persistence/characterization/settings failure/protection/minimal/polling/timeout/gate selection | 180 passed; 0 failed/skipped; 16 s |
| Solution build | Passed; 0 warnings, 0 errors; 0.66 s |
| Complete application suite | 557 passed; 0 failed/skipped; 25 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 657 passed; 0 failed/skipped |
| No form save/admission/shutdown policy or removed shutdown host; private shutdown path; working/staged whitespace, changed documentation links and UTF-8 | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncCloseCommandTests|FullyQualifiedName~HandySyncSettingsPersistenceTests|FullyQualifiedName~HandySyncWorkflowCharacterizationTests|FullyQualifiedName~SettingsFailurePreservationTests|FullyQualifiedName~ProtectedSettingsTests|FullyQualifiedName~MinimalFormTests|FullyQualifiedName~DeviceControlPollingTests|FullyQualifiedName~HandyApiTimeoutTests|FullyQualifiedName~HandySyncGateOwnershipTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m6-2-focused-final.trx" --results-directory artifacts/issue-86-session-close
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-session-close
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-session-close
git diff --check
git diff --cached --check
```

Intermediate results: the migrated selection passed 172 cases and failed the existing poll test's reflection write to the now-read-only form closing alias. Adding the seven new close-command cases produced 179 passes with that same outstanding migration failure. Updating the test to set session closing state preserved its poll-admission assertion; the final 180-case selection and both full suites passed. Reports remain local under Git-ignored `artifacts/issue-86-session-close/`. No manual player/device trial was performed. M6.2 is complete; M6.3-M6.6 and M7 remain pending.


## M6.3 - Unreadable settings and live-session save retry preservation (2026-12-18)

Starting commit: `c709967` (`One session command now owns save/retry and close admission; MainForm gathers inputs, presents errors and performs the permitted final close.`), with a clean working tree. No production changes were needed: Program retains fallback/load-error composition, the session retains its save-permission guard and failed-save rollback, and AppSettings retains protected atomic writes.

Added six real-file/form/session cases in [SettingsFailurePreservationTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/SettingsFailurePreservationTests.cs), complementing existing isolated serializer/file tests and the M6.2 command tests.

| Requirement | Executed evidence |
| --- | --- |
| Unreadable startup settings must not be overwritten | Three `StartupLoadFailurePreventsFormCloseFromOverwritingOriginalEvenAfterEditing` cases trigger a real load failure for malformed JSON, unavailable protected-key decryption or an exclusively locked file. They reproduce fallback/load-error composition and edit current key/pipe, selected script and accepted offset before closing through MainForm/RequestCloseAsync. The writer is never called, original file bytes stay identical, no temporary file remains and shutdown/final disposal completes. The lock is released before closing, proving startup protection remains latched after a transient read failure. |
| Real save failure must preserve the original and live session | Three `RealSaveFailurePreservesFileAndLiveSessionThenRetrySavesFreshInputs` cases fail DPAPI protection through a controlled protector, interrupt a staged write halfway, or deny replacement with a read-sharing file handle. Before error presentation/pumping, the session has restored admission/status with an uncanceled lifetime and live timers. After return, the same player/client, attachment/readiness, protected-entry objects, original file bytes and released gate remain; no device request/stop/disposal or staging residue occurred. |
| Successful retry uses current inputs and orderly shutdown | Each failure case then permits saving and supplies a fresh key/pipe, accepted offset/stroke and waveform preferences. Retry saves/reloads the new values through the real serializer/file path, preserves both key IDs and the secondary ciphertext, reports only the first error, and observes exactly one device stop followed by client disposal. |
| Retain existing policy/compatibility | Existing settings failure/protection, close command, persistence adapter, workflow characterization, compact mode, key collection and first-key connection tests all pass. They retain missing-file/default behavior, invalid/legacy credential handling, rejected saved-script retention, duplicate admission and save-failure retry behavior. |

Temporary files are isolated per test and cleaned up. The tests use actual Windows credential protection for successful saves and controlled HTTP/player doubles; they do not imply a real mpv or physical Handy trial. Existing permanent architecture remains accurate; this task adds verification rather than behavior.

| Check | Actual result |
| --- | --- |
| Focused real-file preservation/close/persistence/protection/characterization/minimal/key collection/first-key regressions | 105 passed; 0 failed/skipped; 6 s |
| Solution build | Passed; 0 warnings, 0 errors; 1.43 s |
| Complete application suite | 563 passed; 0 failed/skipped; 26 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 663 passed; 0 failed/skipped |
| Working/staged whitespace, changed documentation links and changed-file UTF-8 | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~SettingsFailurePreservationTests|FullyQualifiedName~HandySyncCloseCommandTests|FullyQualifiedName~HandySyncSettingsPersistenceTests|FullyQualifiedName~ProtectedSettingsTests|FullyQualifiedName~HandySyncWorkflowCharacterizationTests|FullyQualifiedName~MinimalFormTests|FullyQualifiedName~ConnectionKeyCollectionTests|FullyQualifiedName~FirstKeyConnectionTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m6-3-focused.trx" --results-directory artifacts/issue-86-settings-preservation
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-settings-preservation
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-settings-preservation
git diff --check
git diff --cached --check
```

All runs passed on their first attempt. Reports remain local under Git-ignored `artifacts/issue-86-settings-preservation/`. M6.3 is complete; M6.4-M6.6 and M7 remain pending.


## M6.4 - One composition and final-disposal path (2026-12-18)

Starting commit: `d809c7b` (`Added six real-file regressions confirming overwrite protection and that save failures leave the session alive and retryable`), with a clean working tree. This implements the requested construction/disposal item (M6.4 in PLAN.md).

Added [HandySyncApplication.cs](../../../src/ScriptSyncPilot.HandySync/HandySyncApplication.cs) as the common composition path. It supplies loaded/fallback settings metadata, one persistence adapter, one session and its private settings/logging host. It preserves settings/client/save/reporting/drain/dispatcher injection, plus injected load and owned-dispatcher factories. Existing injected MainForm constructor signatures remain available and route through this object. Program now runs one using-scoped default MainForm; it no longer loads settings or independently owns a dispatcher.

Default dispatcher creation is lazy in CreateSession after WinForms initialization, without requiring MainForm's handle. This avoids owning a native marshaling context before the form initializes and later sharing that context with UI awaits. Explicit dispatchers remain borrowed; owned dispatchers are disposed once by application disposal. Duplicate session construction and construction after disposal are rejected.

MainForm.Dispose is the only production application-disposal call site, and constructor failure uses that same path. Application disposal invalidates session delivery before view components are destroyed; the form then disposes its compact view, registrations and owned tooltip. FormClosed only resets window-mode presentation. The form no longer implements IHandySyncSessionHost or allocates controller/state/dispatcher. Application disposal is idempotent and requests session disposal once; the existing session finalizer retains transition/device/request drain and client/player/gate disposal. Application.DisposalCompleted exposes that drain without requiring notification delivery or a UI pump. Raw disposal still does not add a second save/stop policy; orderly close remains RequestCloseAsync.

Ten new [HandySyncApplicationTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncApplicationTests.cs) cases verify:

- Unused composition does not construct a dispatcher, save settings or create a session during disposal.
- Owned and borrowed dispatcher cases tolerate repeated form/application disposal, reject another session and preserve borrowed dispatcher usability.
- Both views share the composed client, gate, timer and injected settings writer; closing saves once, stops once and disposes device/hosting transports and the owned dispatcher once.
- Credential retrieval failure during form construction disposes the already-created session and only an owned dispatcher.
- Injected startup load success/failure preserves accepted settings or fallback save protection through the session close command.
- Disposal while the device gate is held remains pending, retains the client and later completes gate/client disposal without UI pumping, for both owned and borrowed dispatchers.

Existing dispatch, gate, noncooperative HTTP timeout, shutdown deadline, pending teardown, compact close, save protection/retry and first-key injection tests remain in the focused selection. Permanent [architecture](../../HandySync/ARCHITECTURE.md), [design](DESIGN.md) and [inventory](INVENTORY.md) are updated. Remaining contract/helper cleanup and comprehensive close-during-work verification remain M6.5-M6.6.

| Check | Actual result |
| --- | --- |
| Final composition/dispatch/gate/timeout/polling/minimal/close/settings failure/persistence/characterization/first-key regressions | 189 passed; 0 failed/skipped; 17 s |
| Final solution build | Passed; 0 warnings, 0 errors; 2.12 s |
| Complete application suite | 573 passed; 0 failed/skipped; 26 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 673 passed; 0 failed/skipped |
| Production creation/disposal/host audit, working/staged whitespace, changed documentation links and UTF-8 | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncApplicationTests|FullyQualifiedName~HandySyncDispatchTests|FullyQualifiedName~HandySyncGateOwnershipTests|FullyQualifiedName~HandyApiTimeoutTests|FullyQualifiedName~DeviceControlPollingTests|FullyQualifiedName~MinimalFormTests|FullyQualifiedName~HandySyncCloseCommandTests|FullyQualifiedName~SettingsFailurePreservationTests|FullyQualifiedName~HandySyncSettingsPersistenceTests|FullyQualifiedName~HandySyncWorkflowCharacterizationTests|FullyQualifiedName~FirstKeyConnectionTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m6-4-focused-final.trx" --results-directory artifacts/issue-86-composition
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-composition
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-composition
git diff --check
git diff --cached --check
```

Intermediate results: eager dispatcher creation before WinForms initialization caused the initial migrated run to abort after 21 passes when a late detach continuation posted to a prematurely disposed WindowsFormsSynchronizationContext. Lazy creation in CreateSession restored the context lifetime; the existing shutdown-deadline/noncooperative tests then passed. The new fixture initially needed an explicit HandySync MainForm alias because its namespace also contains the editor MainForm. The corrected nine-case fixture/selection passed 188 cases; adding unused-composition coverage and ordering delivery invalidation before UI destruction produced the final 189-case pass. Both full suites passed on their first final run. Reports remain local under Git-ignored `artifacts/issue-86-composition/`.

No real mpv or physical Handy trial was performed. M6.4 is complete; M6.5-M6.6 and M7 remain pending.


## M6.5 - Remove remaining workflow hosts and obsolete helpers (2026-12-18)

Starting commit: `00e6488` (`Construction and final disposal now use one composition path, with injectable dependencies and explicit owned/borrowed dispatcher lifetimes.`), with a clean working tree. The supplied construction/disposal description was already complete under M6.4; this executes the next M6.5 item in PLAN.md.

Removed IHandySyncSessionHost and IHandyDisconnectHost, the private composition Host and SessionDisconnectHost forwarding class. HandySyncApplication now passes the existing AppSettings object and Action<string> logger directly to the session. Script/session diagnostics use that same sink. Disconnect helpers accept an explicit Action<Exception>; production uses the same stop diagnostic method, and tests retain their observing/throwing callbacks without reporter wrapper objects. All production and direct test constructors/callers are migrated; there is no compatibility host overload.

Removed the unused shutdown-result record/dead timeout assignment, DetachView alias (tests now dispose registration tokens), redundant form snapshot-publication requests, unused MainForm.SessionState alias, and the never-called PublishLog/OnSessionLogMessage surface. The view interface contains only immutable snapshot delivery; actual logging remains on the injected logger. Firmware tests now call the same typed ReadFirmwareGateAsync operation as connection preparation, so the test-only boolean wrapper is removed. Unused no-op/reporter fixtures and a value-health fixture back-reference are gone; active recording fixtures still collect settings/log observations without implementing host contracts.

No functional test cases were removed, no second workflow or resource owner was introduced, and settings format, diagnostic policy, gate cleanup, command ordering and close/save policy are unchanged. Permanent [architecture](../../HandySync/ARCHITECTURE.md), [design](DESIGN.md) and the final [inventory audit](INVENTORY.md) describe the implemented boundaries.

| Migration / verification | Executed evidence |
| --- | --- |
| Explicit dependencies instead of workflow hosts | All session/script/connection/close/health/input/write/waveform/gate fixtures instantiate the real session with settings and logging dependencies. Application composition uses that signature; forms retain only snapshot/input/window presentation. |
| Reporting behavior and resource finalization | Existing connection-state diagnostic-failure cases preserve before-report state assertions, deliberately throwing callbacks, pending request/client/gate retention and final cleanup. Close-command, script failure/disconnect and dispatch cases call the same delegate-based production operations. |
| Registration/snapshot cleanup | Existing unregister/re-register, detached-view delivery, adjustment lifetime, hidden-view and queued stale rendering tests now use token disposal. Their state/revision/cleanup assertions remain. Both forms retain snapshot rendering without publication or write callbacks. |
| Firmware/diagnostic behavior | Existing hardware/firmware privacy and gate-cancellation/stale-client cases now call production ReadFirmwareGateAsync directly; the stale read asserts typed Unknown rather than an adapter boolean. |
| Obsolete helper/test audit | No IHandy*Host, SessionDisconnectHost, unused reporter wrapper, Host property, DetachView, PublishLog, OnSessionLogMessage, ValidateFirmwareAndGateAsync or HandySyncShutdownResult remains in source. Existing functional case count remains 573 application + 100 Common. |

| Check | Actual result |
| --- | --- |
| Final migrated session/workflow/health/state/playback/boundary/write/input/gate/close/connection/dispatch/adjustment/polling/minimal/composition/waveform/diagnostics selection | 320 passed; 0 failed/skipped; 19 s |
| Solution build | Passed; 0 warnings, 0 errors; 0.82 s |
| Complete application suite | 573 passed; 0 failed/skipped; 26 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 673 passed; 0 failed/skipped; no cases removed |
| Removed-contract/caller/publication/counter/resource audit, working/staged whitespace, changed documentation links and UTF-8 | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncScriptLoadCommandTests|FullyQualifiedName~HandySyncScriptWorkflowTests|FullyQualifiedName~HandySyncScriptSafetyTests|FullyQualifiedName~HandySyncValueHealthTests|FullyQualifiedName~HandySyncConnectionStateTests|FullyQualifiedName~HandySyncPlaybackWorkflowTests|FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~HandySyncWriteOrderingTests|FullyQualifiedName~HandySyncConnectionInputTests|FullyQualifiedName~HandySyncGateOwnershipTests|FullyQualifiedName~HandySyncCloseCommandTests|FullyQualifiedName~HandySyncConnectionWorkflowTests|FullyQualifiedName~HandySyncDispatchTests|FullyQualifiedName~HandySyncAdjustmentTests|FullyQualifiedName~DeviceControlPollingTests|FullyQualifiedName~MinimalFormTests|FullyQualifiedName~HandySyncApplicationTests|FullyQualifiedName~HandySyncWaveformSnapshotTests|FullyQualifiedName~ScriptDiagnosticsTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m6-5-focused-final.trx" --results-directory artifacts/issue-86-contract-cleanup
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-contract-cleanup
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-contract-cleanup
git diff --check
git diff --cached --check
```

Intermediate results: the first focused selection passed 141 cases before hang diagnostics stopped WorkerCommitsCompleteWithoutPumpingAndSnapshotsArriveInRevisionOrder after it inherited a WinForms synchronization context from preceding UI cases. The fixture's three headless async tests now run on worker threads, preserving all cases/assertions; that same selection passed 295 cases. Completing unused-surface cleanup and including ScriptDiagnosticsTests produced the final 320-case pass. Both full suites passed on their first run. Reports remain local under Git-ignored `artifacts/issue-86-contract-cleanup/`.

No real mpv or physical Handy trial was performed. M6.5 is complete; M6.6 and M7 remain pending.


## M6.6 - Final close/lifecycle verification (2026-12-19)

Starting commit: `1436978` (`Removed the remaining host interfaces, forwarding wrappers and obsolete helpers. All functional tests were retained.`), with a clean working tree. No production changes were needed. Added twelve direct RequestCloseAsync regression cases in [HandySyncCloseDuringWorkTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncCloseDuringWorkTests.cs); existing lifecycle/file/composition tests are retained.

| Requirement | Executed evidence |
| --- | --- |
| Duplicate close requests | Existing HandySyncCloseCommandTests reject another thread during save, reentrant save/rollback notifications and duplicate requests while final stop is pending. Accepted inputs are not overwritten and saving occurs once. The new noncooperative final-stop case repeats pending duplicate admission through the actual two-second caller budget. |
| Save failure then retry | Existing SettingsFailurePreservationTests exercise real protection, partial staging and denied replacement failures: original bytes/protected entries remain intact, error presentation sees restored admission with live player/client/timers/lifetime, and fresh-input retry saves and stops/disposes once. Command/persistence/characterization tests retain synthetic failure, fresh preference gathering and duplicate-admission coverage. |
| Close during attachment | New CloseCancelsActivePipeAttachmentBeforeTheTransitionDeadline starts a real named-pipe connection attempt to a unique nonexistent endpoint, then closes. Cancellation releases the transition in less than 1.5 s, before the two-second shutdown deadline; no player/attachment or false success log survives, one admitted stop occurs, and final disposal completes. |
| Close during initial setup | Two new CloseDuringInitialConnectionSetupNeverPromotesLateReadiness cases run the real connect preparation through upload into a retained setup request. Close returns with pending teardown; both late success and failure are rejected for installation/readiness/playback. A client with no recorded installed script retains the existing drain/dispose-without-extra-stop rule. |
| Close during replacement upload/setup | Four new CloseDuringReplacementRetainsTransportAndRejectsLateInstallationOrResume cases block upload or setup with late success/failure. Accepted replacement path is saved, setup completion unwinds, and close permission returns with the client/gate retained. After session delivery ends, releasing transport permits final shutdown stop and disposal; upload cancellation sends no later setup, and neither stage sends play/synctime or reports a stale replacement failure. |
| Close during pending/in-flight writes | Four new CloseCancelsDebouncedOrInflightWritesWithoutLateConfirmation cases cover offset and stroke. Accepted values are saved; pending debounce cannot send after close/disposal, and in-flight transport retains ownership until settlement. No canceled write confirms Applied afterward. One final stop follows retained work and precedes device/hosting disposal. |
| Bounded stop / cancellation-ignoring transport | New NoncooperativeFinalStopReturnsByCallerBudgetAndRetainsOwnership holds a ten-second-budget HTTP operation beyond the real two-second close stop budget. Close returns between 1.5 and 3 s with pending teardown, client/gate ownership retained and duplicate admission rejected. Releasing transport after session disposal completes cleanup without UI delivery. Existing caller/request timeout, shutdown deadline, ignored cancellation and late UI-disposal cases retain their complementary coverage. |
| Stop-before-dispose and one final owner | New cases record save/request begin/end/transport-disposal events and verify maximum request concurrency one. For installed clients, admitted final stop follows actual retained request settlement and completes before either transport is disposed. Each device/hosting transport disposes once; final state is not ready/pending and the semaphore is disposed. Existing composition/gate tests preserve owned/borrowed dispatcher lifetime, repeated disposal and stop-before-dispose through both views. |

New tests are headless session tests with controlled HTTP transport and, for attachment cancellation, a local named-pipe client. They use the actual settings-close command and bounded/deferred teardown engine. Late transport success and failure are both covered; no artificial application lifetime flags replace RequestCloseAsync in these cases. Permanent [architecture](../../HandySync/ARCHITECTURE.md) and [inventory](INVENTORY.md) now reflect the completed extraction/verification boundary. M7 still requires its final responsibility audit, integrated/manual trial and PR/archive outcome.

Principal existing fixtures: [HandySyncCloseCommandTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncCloseCommandTests.cs), [SettingsFailurePreservationTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/SettingsFailurePreservationTests.cs), [DeviceControlPollingTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/DeviceControlPollingTests.cs), [HandyApiTimeoutTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandyApiTimeoutTests.cs), [HandySyncApplicationTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncApplicationTests.cs).

| Check | Actual result |
| --- | --- |
| Final close-during-work/command/composition/file-preservation/gate/timeout/polling/script-workflow/characterization/minimal selection | 186 passed; 0 failed/skipped; 21 s |
| Solution build | Passed; 0 warnings, 0 errors; 5.56 s |
| Complete application suite | 585 passed; 0 failed/skipped; 30 s |
| Complete Common suite | 100 passed; 0 failed/skipped; 5 s |
| Total full-suite cases | 685 passed; 0 failed/skipped |
| Verification-only source audit, working/staged whitespace, changed documentation links and UTF-8 | Passed |

Commands from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncCloseDuringWorkTests|FullyQualifiedName~HandySyncCloseCommandTests|FullyQualifiedName~HandySyncApplicationTests|FullyQualifiedName~SettingsFailurePreservationTests|FullyQualifiedName~HandySyncGateOwnershipTests|FullyQualifiedName~HandyApiTimeoutTests|FullyQualifiedName~DeviceControlPollingTests|FullyQualifiedName~HandySyncScriptWorkflowTests|FullyQualifiedName~HandySyncWorkflowCharacterizationTests|FullyQualifiedName~MinimalFormTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m6-6-focused-final.trx" --results-directory artifacts/issue-86-close-verification
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=applications-final.trx" --results-directory artifacts/issue-86-close-verification
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=common-final.trx" --results-directory artifacts/issue-86-close-verification
git diff --check
git diff --cached --check
```

All runs passed on their first attempt. The initial ten new cases/selection passed 184 cases; adding late success/failure during initial connection setup produced the final twelve new cases and 186-case pass. Reports remain local under Git-ignored `artifacts/issue-86-close-verification/`. No real mpv or physical Handy trial was performed. M6 is complete; M7 remains pending.

## M7.1 form ownership audit - 2026-12-19

Starting revision: `921f9da`, clean working tree. Compared the complete MainForm.cs and MinimalForm.cs (including StateCircleButton) with the DESIGN.md target ownership table and dev/README.md convention. Traced their registration, shortcut, window-state and composition helpers, and checked session value initialization. The complete responsibility inventory and source anchors are in [FORM-OWNERSHIP-AUDIT.md](FORM-OWNERSHIP-AUDIT.md).

The audit records two residual ownership exceptions: form-selected startup status and saved-script startup admission. It also records redundant initial slider normalization. All other listed form responsibilities are classified with their view/composition purpose, including the form diagnostic callback and local command-pending flag. These findings are documented, not fixed by this audit; M7.2 availability/callback confirmation remains pending.

| Check | Actual result |
| --- | --- |
| Complete form/member/event inventory versus target table | Completed; both forms and delegated view helpers accounted for |
| Startup fact/command trace | Confirmed F1/F2 exceptions and F3 duplication against composition/session initialization |
| Changed documentation relative links and UTF-8 | Passed |
| Working/staged whitespace checks | Passed |
| Runtime build/tests | Not rerun for documentation-only changes; prior M6.6 results above remain historical evidence (685 full-suite cases), not a new M7 run |
| Physical Handy / real mpv trial | Not performed; remains an explicit later M7 task |

Only M7.1 is marked complete. No production or test files changed, and permanent architecture completion/PR/archive remain pending.

## M7.2 availability and callback boundary confirmation - 2026-12-19

Starting revision: `80db8c9`, clean working tree. The [M7.2 source audit](FORM-OWNERSHIP-AUDIT.md#m72---availability-and-callback-boundary-confirmation) records all eleven flag inputs, control-read classifications and production callback/dependency targets. Availability is independent of rendered controls, and no core operation is implemented through a form callback. Snapshot delivery and the existing form diagnostic sink remain permitted output callbacks; UI input adapters and explicit key/pipe/slider arguments are distinguished from session facts. M7.1 startup ownership findings remain open.

Expanded FormControlPropertiesCannotOverwriteSessionFacts into BothFormsControlPropertiesCannotOverwriteSessionFactsOrAvailability with seven scenarios. Both forms' controls are deliberately changed away from published values. Equal-state publication and an actual new projection retain all session facts/flags despite those changes. Existing headless workflow, command-admission, dispatch and registration tests provide complementary evidence.

| Check | Actual result |
| --- | --- |
| Boundary/dispatch/adjustment/connection/script/input/settings/close selection | 146 passed, 0 failed/skipped; 3 s; first attempt |
| Test build of application dependencies and test project | Passed during focused test command |
| Core source audit for form references, host contracts and Enabled/Text/slider reads | Passed; view input helpers excluded and inspected separately |
| Changed documentation relative links/UTF-8; working/staged whitespace | Passed |
| Full solution build and both complete test projects | Not rerun in M7.2; remains M7.3 |
| Real mpv / physical Handy trial | Not performed; remains later M7 |

Command from repository root:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal --filter "FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~HandySyncDispatchTests|FullyQualifiedName~HandySyncAdjustmentTests|FullyQualifiedName~HandySyncConnectionWorkflowTests|FullyQualifiedName~HandySyncScriptWorkflowTests|FullyQualifiedName~HandySyncScriptLoadCommandTests|FullyQualifiedName~HandySyncConnectionInputTests|FullyQualifiedName~HandySyncSettingsPersistenceTests|FullyQualifiedName~HandySyncCloseCommandTests" --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m7-2-boundary.trx" --results-directory artifacts/issue-86-boundary-verification
```

TRX evidence remains local under Git-ignored artifacts/issue-86-boundary-verification/. Seven cases replace the earlier single main-form mutation case (six additional cases). Production code is unchanged. Only M7.2 is newly marked complete; later integration/manual/permanent-documentation tasks and the recorded startup follow-ups remain pending.

## M7.3 full solution build and complete test projects - 2026-12-19

Starting revision: `d28c737` (`M7.2 complete`), clean working tree on issue/86-complete-handysync-session-extraction. No production or test changes were needed. Built the complete five-project solution, then ran both unfiltered test projects against those binaries with --no-build --no-restore. The two test processes ran concurrently after the successful build, with separate TRX files.

| Check | Actual result |
| --- | --- |
| Full solution Debug build, including restore | Passed; all projects up to date for restore; 0 warnings, 0 errors; 7.68 s |
| Complete ScriptSyncPilot.FunscriptEditor.Tests suite (both applications) | 591 passed; 0 failed/skipped; 30 s |
| Complete ScriptSyncPilot.Common.Tests suite | 100 passed; 0 failed/skipped; 5 s |
| Combined full-suite cases | 691 passed; 0 failed/skipped |
| Failures, hangs, aborts or retries | None; build and both suites passed on their first attempts; blame collector reported all application tests finished |
| Changed documentation UTF-8/relative links and working/staged whitespace | Passed |

The total increased by six from M6.6's 685 because M7.2 expanded one control-mutation case into seven scenarios. The complete suites include the session/controller, WinForms wiring, lifecycle, file/persistence, named-pipe and controlled-transport regressions; this is not only the focused M7.2 selection.

Commands from repository root:

```powershell
dotnet --info
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 30s --blame-hang-dump-type none --logger "trx;LogFileName=m7-3-applications.trx" --results-directory artifacts/issue-86-integration-verification
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal --logger "trx;LogFileName=m7-3-common.trx" --results-directory artifacts/issue-86-integration-verification
git diff --check
git diff --cached --check
```

Reports are local and Git-ignored: artifacts/issue-86-integration-verification/m7-3-applications.trx and m7-3-common.trx. Their counters were checked against the console results.

Environment: Windows x64, OS version 10.0.26300; .NET SDK 11.0.100, MSBuild 18.12.2-1.26529.118. No global.json pins the SDK, so the installed SDK selected by dotnet was used. Projects target net10.0/net10.0-windows; test output confirms .NETCoreApp v10.0. Installed .NET 10 runtime and Windows Desktop runtime permit execution on this machine. No missing workload, restore or environment error occurred.

Limitations: this run covers the default Debug configuration on this Windows environment. It is not a Release/publish/package or other-OS verification. No real mpv playback, physical Handy connection, cloud interoperability or manual full/minimal window trial was performed. Those manual checks remain later M7 work. Passing automation does not resolve M7.1's startup status/load-admission ownership findings or redundant slider initialization; those remain documented follow-ups. Permanent architecture completion and PR/archive outcome remain pending. M7.3 alone is newly marked complete.

## M7.4 manual full/minimal trial

Result: all requested manual checks passed, including full/minimal transitions during playback and connection, script drops/replacement, sliders and external value changes, shortcuts, geometry, tooltips and opacity.

Observation: once, the tooltip for a slider in the minimal window remained attached to the mouse pointer as it moved across other applications and back to the main form. Restarting the application cleared it. The behavior could not be reproduced afterward. No other failures were observed.

This is a manual user-reported trial; no automated test or real-device evidence is implied beyond the user's report. M7.4 is complete; permanent architecture documentation and PR/archive outcome remain pending.

## M7.5 close and settings trial

Result: user confirmed the compact-window close control returns to MainForm, closing MainForm shuts down once, and settings save/retry works. This is a manual user-reported result.

## M7.6 permanent architecture update

Updated [dev/HandySync/ARCHITECTURE.md](../../HandySync/ARCHITECTURE.md) to describe session/workflow/composition ownership and the remaining MainForm and MinimalForm responsibilities. It now points to the form ownership audit for the startup status/notice choice, saved-script existence/admission policy, and redundant initial slider normalization. It also records the compact view's local presentation and close behavior and removes the obsolete statement that integration/manual trial remained pending. No production code changed for M7.6.
