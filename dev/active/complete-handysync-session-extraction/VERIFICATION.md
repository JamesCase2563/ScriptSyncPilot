# HandySync session extraction verification

Updated: 2026-12-14. Issue: [#86](https://github.com/JamesCase2563/ScriptSyncPilot/issues/86).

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
