# FunscriptEditor session extraction verification

Updated: 2026-12-20. Issue: [#87](https://github.com/JamesCase2563/ScriptSyncPilot/issues/87).

Current status: planning. No baseline build/test run or manual trial is recorded yet. M1 must capture actual results before implementation changes begin. See the [plan](PLAN.md) and [design](DESIGN.md).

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
