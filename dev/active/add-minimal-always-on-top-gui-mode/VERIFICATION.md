# Issue 64: Minimal always-on-top GUI mode verification

## M8 result — 2026-12-12

Automated integration verification is complete on Windows with .NET 10. The full solution builds with zero warnings and zero errors. Both test projects pass: 100 Common tests and 320 FunscriptEditor/HandySync tests, for 420 passed, zero failed, zero skipped.

The final behavior incorporates the user-reviewed changes: a MainForm Minimal mode button, a 220 × 132 logical-pixel compact client area, no Full view button, X returning to MainForm, and 30% resting / 70% hover opacity. Physical-device playback and additional display configurations remain manual checks; simulated transports do not certify those environments.

## Integration evidence

- [x] MainForm's Minimal mode button enters the compact view; the View menu has been removed. Ctrl+Shift+M also enters it.
- [x] Escape, Ctrl+Shift+M, and compact-window X restore MainForm. X preserves the session and does not save settings or shut down the application.
- [x] Repeated transitions reuse the same MinimalForm, controller, Handy client, mpv session, and controller polling/synchronization timers.
- [x] Bounds, maximized state, and prior TopMost are restored. MinimalForm is topmost only while visible.
- [x] Compact controls fit within their parent bounds at the test machine's display scale. Only three state buttons and two sliders are present; no numeric labels, configuration fields, log, or waveform appear.
- [x] Offset stays horizontal; stroke range stays vertical. Slider accessibility names and state-button names are present.
- [x] Published Attached/Detached, Connected/Disconnected, and Playing/Paused states update the indicators and action availability.
- [x] Compact attach/play/pause/detach works against a local simulated mpv named pipe, with exactly six property subscriptions and the same session after switching modes.
- [x] Compact connect/disconnect works against an injected HTTP transport, including firmware/capability reads, clock sampling, script upload/setup, and device-value adoption.
- [x] Keyboard edits to both compact sliders produce exactly one debounced HTTP write each and update the main view. The accepted offset/stroke values and script object survive repeated X/reentry cycles.
- [x] Explicit compact disconnect stops the installed script and disposes the client once. Closing MainForm while still connected also stops and disposes it once.
- [x] Closing MainForm while compact disposes both views and the shared session, saves once, and completes controller disposal. Repeated disposal does not repeat device stop/disposal.
- [x] A settings-save failure leaves minimal mode usable; retrying MainForm close succeeds.
- [x] The single hover timer runs while MinimalForm is visible, stops while hidden, and is reused across transitions. The view disposes it.
- [x] Full solution build and tests pass.

`MinimalFormTests` contains 11 passing STA test cases. `HandySyncSessionBoundaryTests` supplies additional state-publication deduplication, view detach, stale-generation, connection, disconnect, and shutdown coverage. Existing polling, write, playback, and disposal tests also run in the complete suite.

## Commands and results

Run from the repository root on Windows, 2026-12-12:

```text
dotnet build src/ScriptSyncPilot.slnx --no-restore -m:1 --verbosity minimal
```

Passed: zero warnings, zero errors.

```text
dotnet test src/ScriptSyncPilot.slnx --no-build --no-restore -m:1 --verbosity minimal
```

Passed: Common 100/100; FunscriptEditor/HandySync 320/320. Total 420 passed, zero failed, zero skipped.

## Manual verification and limits

The user reviewed the compact layout and opacity interactively in this conversation and approved the 30% / 70% settings. Automated tests verify layout containment, state, commands, and lifecycle; they do not establish actual physical Handy motion, real mpv video playback, stacking against other applications, or readability at every display scale.

| Scenario | Expected result | Result |
|---|---|---|
| Compact footprint and hover transparency | Small view, less transparent over controls and title bar | User approved appearance; automated timer lifecycle verified |
| Switch repeatedly and use X | Same live session; X returns to MainForm | Automated pass |
| MainForm button and keyboard shortcuts | Enter with button/Ctrl+Shift+M; return with X/Escape/Ctrl+Shift+M | Automated pass |
| Physical Handy and actual mpv playback | Connect, adjust offset/stroke, play/pause, and retain sync across transitions | Pending physical-device/real-player check; simulated transports pass |
| Stacking above other applications | MinimalForm remains above the player and other normal windows | TopMost property verified; external-window check pending |
| Multiple monitors and 125%/150%/200% display scales | Text/sliders remain legible and within bounds after moving between displays | Pending; local-scale containment passes |
| Close MainForm while compact and connected | Shared shutdown runs once and releases resources | Automated pass with simulated connected device |

## Drag-and-drop follow-up — 2026-12-12

Both HandySync views accept one existing `.funscript` or `.json` file, including drops over child controls, and reuse the existing script-load/replacement path without changing modes. Native drop registration happens once when each form is first shown, keeping OLE registration within the visible UI lifecycle and avoiding a new registration requirement for unshown form instances.

Four `FunscriptFileDropTests` cases cover main/compact child-control drops, case-insensitive extensions, shared state and unchanged mode, unsupported/multiple/missing/non-file input, invalid contents preserving the current script, and rejection during shutdown. No test threading attributes or existing application behavior were changed to accommodate drop support.

Final verification:

```text
dotnet build src/ScriptSyncPilot.slnx --no-restore -m:1 --verbosity minimal
dotnet test src/ScriptSyncPilot.slnx --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 45s
```

Build passed with zero warnings/errors. Tests passed: Common 100/100 and FunscriptEditor/HandySync 324/324; total 424 passed, zero failed/skipped. Explorer drag/drop and replacement while connected to physical hardware remain manual trial checks. ScriptEditor drag-and-drop is outside this follow-up's current HandySync scope.

## Trial follow-up — position and playback keys, 2026-12-12

The user reported the trial complete and working, with compact-position retention and focused-window playback keys requested as follow-ups. The report did not specify device/player versions or display-scale coverage, so it does not independently resolve every environment-specific row above. The new behaviors below require a short manual retest after this change.

MinimalForm now retains its position between mode switches and round-trips its optional X/Y coordinates through the existing settings-save workflow. Restoration clamps it to a current monitor's working area, including when stored coordinates refer to a disconnected display. Startup remains in normal mode.

Both forms translate Space into a shared-controller playback toggle. Space over an attachment/connection button does not click that button, and held-Space repeats do not repeatedly toggle. Left/Right seek -/+5 seconds; Up/Down seek +60/-60 seconds. Text fields keep their keyboard input and focused device sliders keep arrow adjustment.

New position tests cover mode switches, normal close/save/reload, and off-screen coordinates. The mpv named-pipe integration test now verifies Space in both windows, character/repeat suppression, and all four relative seek commands on the existing session. A focused input test verifies text and slider exclusions. The focused MinimalForm/settings selection passed 19 tests.

Final commands:

```text
dotnet build src/ScriptSyncPilot.slnx --no-restore -m:1 --verbosity minimal
dotnet test src/ScriptSyncPilot.slnx --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 45s
```

Build passed with zero warnings/errors. Tests: Common 100/100; FunscriptEditor/HandySync 327/327; total 427 passed, zero failed/skipped.

## Compact tooltips follow-up — 2026-12-12

MinimalForm now provides current offset/stroke values and adjustment guidance in slider tooltips, and current Attached/Connected/Playing states with next-action or availability hints in the three button tooltips. Container summaries also expose unavailable controls' states. Tooltip ownership and disposal remain in MinimalForm; MainForm tooltips were not changed.

The added STA regression verifies live tooltip updates for changing slider values, active/inactive button states, unavailable controls, closing, and all compact child controls. The focused MinimalForm suite passed 15/15 using:

```text
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~MinimalFormTests" --verbosity minimal
```

Rendering, including tooltip updates after asynchronous commands, is marshalled to the view's UI thread and ignores disposed/disposing views. The final focused run rebuilt successfully without compiler warnings. Full solution build also passed with zero warnings/errors; the full suite passed Common 100/100 plus FunscriptEditor/HandySync 328/328 (428 total, zero failed/skipped), using the build and full-suite commands recorded above. Native hover appearance, especially over disabled areas, remains an interactive trial check.

## PR review — queued seek playback eligibility

The controller's position-change seek path now rechecks `session.IsPaused` and `session.Speed == 1.0` after acquiring the device-command gate, alongside the existing identity/readiness check. This prevents an HSSP play from a seek queued while eligible when mpv subsequently pauses or leaves confirmed 1x before the gate opens.

Five direct-controller regression cases hold the gate while queueing a seek, then change pause/speed before releasing it. The paused, 0.5x, 2x, and unknown-speed cases reproduced the defect before the guard was added; all now skip the HTTP command and success log while releasing the gate. The unchanged playing/1x case still sends one HSSP play and logs resync. The focused session-boundary and session-replacement selection passed 23 tests:

```text
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~QueuedPlaybackCallbackIsSuppressedAfterMpvSessionReplacement" --verbosity minimal
```

Full solution validation also passed using the build/full-suite commands above: zero build warnings/errors; Common 100/100 plus FunscriptEditor/HandySync 333/333, for 433 passed and zero failed/skipped.

## PR review — queued synchronization playback eligibility

`SynchronizePlaybackAsync` now rechecks paused state and confirmed 1x speed after acquiring the device-command gate, alongside identity/readiness. A tick queued while eligible cannot send HSSP synctime after mpv pauses or changes rate before the gate opens.

The direct-controller regression matrix now covers both seek and sync (10 cases total). The four new ineligible sync cases reproduced unwanted HTTP calls before the fix; all now send no command and release the gate. Unchanged playing/1x still sends one synctime request. The same focused command recorded above passed 28 tests after the sync fix.

Full solution validation passed using the recorded build/full-suite commands: zero build warnings/errors; Common 100/100 plus FunscriptEditor/HandySync 338/338, for 438 passed and zero failed/skipped.

## PR review — detach script readiness

`DetachMpvAsync` now restores playback readiness only when stopping was requested, the captured client remains current, `InstalledScriptClient` matches that client, and `InstalledScriptVersion` matches the selected `ScriptVersion`. Failed restoration of a newly selected script therefore cannot produce a false Handy-ready state or permit subsequent playback of the stale/unconfigured script.

Five direct-controller cases cover actual upload/setup HTTP failures, stale installed version, a different installed client, and successful restoration. The four invalid cases reproduced false readiness before the fix; they now stay unready, avoid the Handy-ready status, and send no HSSP play on a subsequent playing session. Successful restoration installs the selected version, reports ready, and permits playback. Both command and transition gates are released.

Focused verification passed 47 tests using:

```text
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~HandySyncSessionBoundaryTests|FullyQualifiedName~HandyScriptSetupOrderingTests|FullyQualifiedName~MinimalFormTests" --verbosity minimal
```

Full solution validation passed using the recorded build/full-suite commands: zero build warnings/errors; Common 100/100 plus FunscriptEditor/HandySync 343/343, for 443 passed and zero failed/skipped.

## PR review — range-slider Space input

The shortcut router now excludes Space on a focused range slider before handling either key-down or character messages. Both main and compact regression cases reproduced interception before the fix; they now verify unconsumed Space messages and dispatch Space followed by Up through the slider's key-message path. The upper endpoint changes while the lower endpoint stays unchanged, confirming thumb selection remains available. Existing button-focused play/pause and repeat-suppression coverage also passes. The compact stroke tooltip now documents Space endpoint selection.

Verification rebuilt successfully without warnings and passed 34 focused tests:

```text
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~MinimalFormTests|FullyQualifiedName~DeviceSliderControlTests" --verbosity minimal
```

## PR review — polling recovery deferred by slider adjustment

Offset and stroke now track pending unknown-state recovery independently of consecutive request failures. A successful read resets the failure count immediately, while pending display recovery remains until adoption is allowed. An eligible unchanged read marks the value applied; changed-value adoption, confirmed writes/initial adoption, and client replacement also clear the relevant pending state. Existing edit-version, pending/failed-write, in-flight-write, and multi-view drag guards remain in force.

Four regressions reproduced the stuck unknown state for offset/stroke while either the poll host or another attached view was adjusting the slider. Each test marks the endpoint unknown after three failures, performs an unchanged successful read during the drag, verifies failure-counter reset without premature display recovery, introduces one further failure, then performs another successful read while still dragging. The unchanged read after adjustment ends must restore applied without writing or altering values. All four failed before the fix and now pass.

The polling suite passed 53 tests using:

```text
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --no-restore -m:1 --filter "FullyQualifiedName~DeviceControlPollingTests" --verbosity minimal
```

Full solution validation passed using the recorded build/full-suite commands: zero build warnings/errors; Common 100/100 plus FunscriptEditor/HandySync 349/349, for 449 passed and zero failed/skipped.

## PR review — normal restore geometry

Minimal-mode entry now captures `Bounds` only for normal MainForm state and `RestoreBounds` for maximized/minimized states. The snapshot therefore contains the normal restore rectangle alongside the independent window-state value.

Two new STA cases exercise three round trips each from maximized/minimized states, checking the restored state, normal restore rectangle, and actual size/location after returning to normal. The focused MinimalForm suite passed 19 tests using its recorded command above. A manual maximize → minimal → full → unmaximize check can confirm the native window-manager behavior in the user's display configuration.

The solution build passed with zero warnings/errors. An initial full run timed out after 45 seconds of inactivity in `CompactConnectionAndSlidersUseOneDeviceAcrossModeSwitchesAndShutdown`; the new bounds tests passed in the focused run. A full rerun without further source changes passed Common 100/100 and FunscriptEditor/HandySync 351/351 (451 total, zero failed/skipped), including both compact-device cases and both bounds cases. The timeout did not recur on that rerun; its cause is not established. The diagnostic sequence/dump remains under `src/tests/ScriptSyncPilot.FunscriptEditor.Tests/TestResults/1a09e49b-c295-4719-8c23-b10f2929f89a/`.

Passing full-rerun command:

```text
dotnet test src/ScriptSyncPilot.slnx --no-build --no-restore -m:1 --logger "console;verbosity=normal" --blame-hang-timeout 45s
```

## PR review — one playback command ordering implementation

Both remaining MainForm resume workflows (connection and script replacement) now call `SessionController.HandleMpvPauseChangedAsync`, sharing the controller's command generation with seek/sync/rate and observed playback changes. Removed the superseded MainForm mpv lifecycle, transport, observation, failure, timing/counter implementations and controller playback fallback delegates. Removed obsolete host callbacks and mirrored attach/detach/transport flags. Form inputs/presentation and connection/script orchestration remain; this does not claim all remaining #86 extraction work is complete.

Existing polling/playback ordering, shutdown, timeout/cancellation, rate, mpv error reporting, and session-replacement tests now call controller APIs. Assertions retain diagnostic distinctions, cancellation silence, command ordering, stop/cleanup behavior, and stale-result rejection. The migrated controller failure policy now preserves the legacy timeout/caller-cancellation and non-1x stop-failure diagnostics. Queued view observations/status/disconnect callbacks keep their originating session and reject a later replacement.

Two new workflow regression cases hold a resume HTTP request until a newer controller synchronization command has queued, then fail the resume. Both connection and script-replacement scenarios verify the newer sync reaches the device, readiness and the sync timer remain active, and no obsolete play-failure log is published. Script-ordering and session-replacement focused tests passed 9/9. An initial migration run exposed the queued-disconnect timing difference; after restoring queued identity-checked callbacks, that regression passes.

Final validation:

```text
dotnet build src/ScriptSyncPilot.slnx --no-restore -m:1 --verbosity minimal
dotnet test src/ScriptSyncPilot.slnx --no-build --no-restore -m:1 --verbosity minimal --blame-hang-timeout 45s
```

Build: zero warnings/errors. Common: 100/100; FunscriptEditor/HandySync: 353/353. Total: 453 passed, zero failed/skipped.

## Earlier milestone evidence

M1–M6 established shared state/host/view contracts, controller ownership of Handy/mpv resources, device polling and writes, connection/setup/disconnect, and coordinated shutdown. M6 passed 309 HandySync/editor tests. M7 added six compact-view integration cases and passed 315 tests plus a clean solution build on 2026-12-11. M8 extends that coverage and supersedes the earlier menu/Full view/compact-close-shutdown design.
