# Issue 64: Minimal always-on-top GUI mode verification

## Verification checklist

### M1 characterization evidence

- [x] Current window is the single HandySync `MainForm`; no secondary utility window exists.
- [x] Current docked regions and ownership are documented in `DESIGN.md`.
- [x] Existing close lifecycle, session ownership, and absence of `TopMost` handling are documented.
- [x] Proposed minimal control set is identified: horizontal offset, vertical stroke range, and red/green Attached, Connected, and Playing indicators.

### M2 implementation evidence

- [x] Added `MinimalModeStateMachine` with idempotent enter, exit, and reset operations.
- [x] MainForm enter/exit hooks snapshot and restore bounds, window state, focus intent, and prior `TopMost`.
- [x] Closing clears minimal-mode state before shutdown.
- [x] HandySync build passed with 0 warnings and 0 errors.
- [ ] Add focused automated state-machine and MainForm transition tests.

- [ ] View-menu command is present, labeled clearly, and has the documented shortcut.
- [ ] Minimal mode reduces the window to the intended compact layout.
- [ ] Minimal mode sets `TopMost` and leaving the mode restores the previous value.
- [ ] The compact layout has an obvious exit path.
- [ ] Play/pause, seek/navigation, timeline editing, and required status controls remain usable.
- [ ] Script contents, dirty state, undo/redo history, video path, mpv session, and device connection survive mode transitions.
- [ ] Repeated toggles do not duplicate controls or event handlers.
- [ ] MainForm and MinimalForm share one session/controller; no duplicate mpv, Handy client, timers, or write paths exist.
- [ ] Closing the main window closes MinimalForm and performs shared shutdown once.
- [x] Added `HandySyncSessionState` and `HandySyncSessionViewState` for shared Attached, Connected, Playing, closing, and status notifications.
- [x] Added `HandySyncSessionController` as the shared command boundary for attach/detach, connect/disconnect, and play/pause.
- [x] Expanded the controller boundary to include offset and stroke-range changes for additional future views.
- [x] Moved mpv/Handy references, timers, cancellation, command gates, and final disposal ownership into `HandySyncSessionController`.
- [ ] Move the underlying async lifecycle ownership out of MainForm before MinimalForm is added.
- [x] Establish `IHandySyncSessionHost` and `IHandySyncSessionView` contracts before moving lifecycle implementations.
- [x] Added both contracts and made MainForm implement them.
- [x] Focused boundary tests passed: 2/2.
- [ ] Verify device lifecycle extraction independently from mpv lifecycle extraction.
- [x] M2.5.3.b progress: device-write/polling state and cancellation resources now belong to the controller; HandySync build passes.
- [x] Offset and stroke writes now debounce and execute through controller-owned scheduling; build and focused boundary tests pass.
- [x] Device polling orchestration, busy-state protection, and command-gate ownership now run through the controller; HandySync build passes.
- [x] Added `DevicePollSnapshot` and `IHandyDevicePollHost`; MainForm implements the poll boundary and HandySync builds cleanly.
- [x] Controller now performs offset/stroke/temperature reads, stale-client checks, adoption decisions, cadence, and failure counting; HandySync build passes.
- [ ] Verify mpv lifecycle extraction independently from shutdown/teardown extraction.
- [ ] Minimize/restore, move/resize, and close behave correctly in both modes.
- [ ] Accessibility names/descriptions exist for the mode command and compact controls.
- [ ] Offset remains horizontal and stroke range remains vertical in minimal mode.
- [ ] Minimal mode omits connection key, IPC pipe, funscript path, log, waveform, and normal-mode configuration controls.
- [ ] Attached, Connected, and Playing indicators are self-drawn circles and accurately track their respective states.
- [ ] Indicator text uses `Attached`/`Detached`, `Connected`/`Disconnected`, and `Playing`/`Paused`.
- [ ] No numeric offset or stroke-range value labels are displayed.
- [ ] Existing editor and solution tests remain green.

## Automated checks

Commands to run after implementation:

```text
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~Minimal|FullyQualifiedName~AlwaysOnTop|FullyQualifiedName~MainForm" --verbosity minimal
dotnet build src/ScriptSyncPilot.slnx --no-restore -m:1 --verbosity minimal
dotnet test src/ScriptSyncPilot.slnx --no-build --no-restore -m:1 --verbosity minimal
```

Record the date, environment, exact command, and pass/fail count here. Do not claim manual window behavior from automated tests alone.

## Manual test matrix

### M7 automated verification

- Added six STA integration tests in `MinimalFormTests` covering repeated mode transitions, view reuse, window restoration, slider sharing and orientation, status labels and action availability, compact close, and settings-save retry.
- Exercised compact attach/play/pause/detach against a simulated mpv named pipe, including preservation of the same session across mode transitions.
- Updated the disposal regression to await controller resource disposal after the UI closes and late device transport drains.
- Full test project passed with 315 tests, zero failures, and zero skipped tests using `dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --verbosity minimal`.
- Solution build passed with zero warnings and zero errors using `dotnet build src/ScriptSyncPilot.slnx --no-restore -m:1 --verbosity minimal`.
- These checks ran on Windows on 2026-12-11. Manual checks with a physical Handy, actual mpv playback, other applications, and multiple display scale factors remain for M8.

| Scenario | Expected result | Result |
|---|---|---|
| Enter minimal mode with video loaded | Compact window appears and stays above mpv/other windows | Pending |
| Play, pause, seek, and navigate points | Existing playback and navigation behavior is unchanged | Pending |
| Edit timeline and undo/redo | Edits and history remain intact | Pending |
| Toggle minimal mode repeatedly | One consistent layout; no duplicated controls or callbacks | Pending |
| Move/resize/minimize/restore | Window remains usable and mode state is consistent | Pending |
| Leave minimal mode | Prior layout, bounds, focus behavior, and `TopMost` value are restored | Pending |
| Close while minimal | Clean shutdown without stale callbacks or errors | Pending |
