# Add Keyboard Controls for Playback Speed — Verification

**Status** · In Progress. The implementation checklist is pending completion.

The current speed input uses the existing 0.05× step and current minimum/maximum speed settings. The **Player rate** readout already follows mpv observations. The timeline already claims Ctrl+Up/Down for point navigation and Left/Right for the transport commands. [Issue #73](https://github.com/JamesCase2563/ScriptSyncPilot/issues/73) · [Plan](PLAN.md)

## Automated acceptance checks

- [ ] **Focus and modifiers.** With the timeline focused, verify plain Up/Down reach the WinForms input-key path and request the correct direction. With focus in a text box, speed input, slider, or dialog, verify native handling and no timeline speed request. Verify Ctrl+Up/Down and Ctrl+Enter retain their point-navigation behavior, Shift/Alt+Up/Down do not change speed, and the Left/Right transport bindings still work.
- [ ] **Step size and limits.** Verify Up and Down apply the existing 0.05× step and two-decimal rounding from representative in-range rates. Verify clamping to the current minimum/maximum, with no further write on outward presses at either limit. Verify an observed rate outside the editor range remains visible, and that inward/outward presses follow the plan's supported-limit behavior. Exercise the corresponding behavior below the current minimum.
- [ ] **Rapid input and observed feedback.** Start at an observed 1.00×, delay the observation, and press Up three times. Verify the final requested rate is 1.15× and the readout changes only as mpv observations arrive. Cover an intermediate observation during the burst, then an external change after it settles. Verify observation updates cause no echo writes. Verify the spinner and 1× reset still work and that a newer control input takes precedence over queued keyboard changes.
- [ ] **Session lifecycle.** Verify the shortcut sends no write while detached or before the first observation. Exercise a failed write and a session replacement with a request pending. Verify recovery starts from the current observation, with no stale request or readout reaching the replacement session.
- [ ] **Editor state.** Verify that a speed shortcut leaves script actions, selection, zoom, undo/redo, and dirty state intact and issues no play, pause, or seek command.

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
