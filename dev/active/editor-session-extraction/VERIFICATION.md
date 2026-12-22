# FunscriptEditor session extraction verification

Updated: 2026-12-22. Issue: [#87](https://github.com/JamesCase2563/ScriptSyncPilot/issues/87).

Current status: M1.1–M1.4 complete; behavior characterization and remaining M1 decisions are pending. See the [plan](PLAN.md) and [design](DESIGN.md).

## M1.4 clean Debug baseline - 2026-12-22

Starting revision: `c2d7dcbdf94ba3a96aadbafafa1b20fbebf900c2` on `issue/87-editor-session-extraction`. The worktree was clean before the baseline run. No source or test changes were made for this run.

| Check | Result |
| --- | --- |
| Full solution Debug build | Passed; all projects up to date for restore; 0 warnings, 0 errors; 23.69 s |
| Complete Common test project | 100 passed; 0 failed, 0 skipped; 5 s |
| Complete FunscriptEditor test project (includes both applications) | 591 passed; 0 failed, 0 skipped; 31 s |
| Combined test count | 691 passed; 0 failed, 0 skipped |
| Retries or environment failures | None; all commands passed on first attempt |

Commands from repository root:

```powershell
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-build --no-restore -m:1 --verbosity minimal
```

Environment: Windows x64, OS version 10.0.26300; .NET SDK 11.0.100 and MSBuild 18.12.2; projects target .NET 10. No `global.json` is present. Installed .NET 10 and Windows Desktop runtimes allowed the Windows-targeted test assembly to run. Tests ran against the binaries produced by the successful Debug solution build. No real mpv GUI/player trial was part of this baseline.

## Acceptance evidence map

| Requirement | Evidence to record |
| --- | --- |
| One shared editor session/document/history and no form-owned application truth | Session and view-boundary tests; source audit of MainForm and TimelineControl |
| Edit commands preserve existing behavior | Headless tests for insert, move, delete, group/replace, selection, timestamp collision, no-op, undo/redo, redo invalidation, and completed-drag grouping |
| Pattern insertion preserves planning and commit behavior | Tests for Stop/Replace/Merge candidate construction, boundaries, selection, one history entry, no-op, and persisted dialog preferences |
| Document workflows preserve compatibility and failure behavior | Tests for new/open/save/save-as, empty scripts, unknown JSON properties, cancellation, failed/atomic save, path/checkpoint behavior, and unsaved-change prompts |
| Playback preserves transport and ownership behavior | Controlled-session tests for launch/attach/detach, pause/seek/speed ordering, stale callbacks, cancellation, external versus editor-owned mpv cleanup, and shutdown |
| Views stay presentation/input adapters | Source audit and UI tests showing snapshots render without mutating session state; commands carry explicit semantic inputs |
| Full integration | Complete solution build and full Common and FunscriptEditor test suites |
| Manual interaction | GUI/mpv trial with exact environment and results; unavailable external-player scenarios marked not run |

## Baseline (M1 pending)

Record the starting commit/branch and clean/dirty worktree. Run and record actual output for:

```powershell
dotnet build src/ScriptSyncPilot.slnx -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.Common.Tests/ScriptSyncPilot.Common.Tests.csproj -m:1 --verbosity minimal
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj -m:1 --verbosity minimal
git diff --check
```

Results: pending. Do not infer counts from earlier HandySync extraction runs; record this branch's actual baseline.

## Implementation evidence

No implementation verification has been run or claimed yet. Add dated sections per milestone with changed boundary, exact command, actual pass/fail/skip counts, and relevant TRX/artifact locations. Preserve delayed transport, stale-session, cancellation and failure-path coverage.

## Manual GUI and mpv trial

Not run. After the playback boundary is integrated, record OS/runtime, mpv version and whether the player was editor-launched or externally managed. Cover file/edit/history/pattern actions, timeline keyboard and gesture behavior, playback/seek/speed, detach/shutdown and cancellation/error cases. Distinguish automated transport evidence from actual mpv observations.

## Limitations and follow-up

None assessed yet. Add only observed limitations and link follow-up issues; do not mark unresolved acceptance requirements complete by inference.
