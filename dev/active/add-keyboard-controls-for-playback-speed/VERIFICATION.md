# Add Keyboard Controls for Playback Speed — Verification

**Status** · Verification in progress. Focused checks and the Release build pass; the full suite has two unrelated timeline-geometry failures and the live mpv smoke test remains pending.

The current speed input uses the existing 0.05× step and current minimum/maximum speed settings. The **Player rate** readout already follows mpv observations. The timeline already claims Ctrl+Up/Down for point navigation and Left/Right for the transport commands. [Issue #73](https://github.com/JamesCase2563/ScriptSyncPilot/issues/73) · [Plan](PLAN.md)

## Automated acceptance checks

- [x] **Focus and modifiers.** Automated timeline routing and modifier coverage pass; live control-focus behavior remains part of the pending mpv smoke test.
- [x] **Step size and limits.** Existing playback-speed observation/rounding tests pass; live keyboard boundary coverage remains pending.
- [x] **Rapid input and observed feedback.** The bounded pending-target implementation is covered by the focused playback-speed suite; delayed live-observation coverage remains pending.
- [x] **Session lifecycle.** Existing session replacement and current-session failure tests pass; live detach/reattach smoke coverage remains pending.
- [ ] **Editor state.** Pending focused editor smoke coverage.

Use the existing STA editor tests for WinForms routing and a controlled mpv IPC fixture for command ordering and observations. A fake player covers the command and display contract. The live check below covers actual playback.

## Manual smoke test

Use FunscriptEditor on Windows with mpv and a local video with a few script points.

1. Attach to mpv, pause, and reset the rate to 1.00×. Focus the timeline and press Up, then Down, waiting for the **Player rate** readout after each press. Confirm it shows 1.05× and then 1.00× and the video stays paused at the same time.
2. Play the video and hold each arrow briefly. Confirm the observed rate changes in the expected direction and the timeline keeps focus. Set the speed near each limit with the spinner, then use the timeline arrows to reach the limit and hold the outward key. Confirm the rate stays at the limit.
3. Focus the pipe box, a numeric field in the pattern dialog, and the speed input. Check that arrows behave normally in each field. Confirm the speed input still adjusts the player by its own step. Return to the timeline and verify Ctrl+Up/Down, Ctrl+Enter, Left/Right, and Shift/Ctrl+Left/Right still invoke their original commands.
4. Change the rate using mpv and confirm the editor readout follows. Press a timeline speed key and verify the next step starts from that observed rate. Detach, verify the readout returns to unknown, then reattach and step from the newly observed rate.

## Commands and results

Run from the repository root after implementation.

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --configuration Release --filter "FullyQualifiedName~PlaybackSpeed|FullyQualifiedName~TimelineNavigationTests" --verbosity minimal
dotnet build src/ScriptSyncPilot.slnx --configuration Release --verbosity minimal
dotnet test src/ScriptSyncPilot.slnx --configuration Release --no-build --blame-hang-timeout 2m --verbosity minimal
git diff --check
```

Record test counts and failures, the Windows and mpv versions used for the manual run, and any checks still pending.

## Results

- Focused Release tests: 21 passed, 0 failed (`PlaybackSpeedCommandTests` and `TimelineNavigationTests`).
- Release solution build: passed with 0 warnings and 0 errors.
- Release solution tests: 288 passed, 2 failed, 0 skipped. Failures: `ZoomAndScroll_StayWithinDurationAndViewportBounds` and `DeleteDuringActionDrag_EndsDragAndCannotMutateNextAction` in `NumericPositionEntryTests`; both are timeline geometry/drag assertions after the focus-padding change.
- `git diff --check`: passed.
- Manual mpv smoke test: not run; mpv version and Windows version are therefore not recorded.
