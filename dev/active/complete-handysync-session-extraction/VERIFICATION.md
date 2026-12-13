# HandySync session extraction verification

Updated: 2026-12-13. Issue: [#86](https://github.com/JamesCase2563/ScriptSyncPilot/issues/86).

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
