# M7.1 - Remaining form responsibilities

Audited 2026-12-19 against the [target ownership table](DESIGN.md#target-ownership) and [development convention](../../README.md#ui-and-application-logic-boundaries). Starting revision: `921f9da`, clean working tree. This is a source audit of both complete form files, their input/presentation helpers and the corresponding composition/session boundaries. Source line numbers below refer to that revision.

The forms no longer implement script replacement, connection preparation, playback/device coordination, polling, writes, save/retry admission or resource teardown. Most remaining responsibilities belong in the view. Three startup details in MainForm warrant explicit follow-up; documenting them completes the audit, not the later M7.2 boundary check or M7 integration trial. No production code was changed for this task.

## Comparison with the target table

| Target owner | Current boundary observed from the forms | Assessment |
| --- | --- | --- |
| Session controller | Forms invoke load, connect/disconnect, attach/detach, pause/play, seek, offset/stroke, refresh and close commands. Snapshots provide accepted values, health, readiness, playback observations and command availability. | Matches for interactive workflows. Startup status publication is the exception F1 below. |
| Focused script workflow | Browse, startup and both drop surfaces reach SessionController.LoadScript; parsing, selection, revision, replacement and installation remain outside the forms. | Startup existence/admission policy still precedes that command in MainForm; see F2. |
| Focused connection workflow | Forms pass current key/pipe strings explicitly and select the requested toggle action from the published snapshot. No client creation, preparation, capability adoption, clock sampling, setup or failure/resume orchestration remains in either form. | Matches the target. |
| Settings persistence adapter | MainForm gathers UI preferences and current editable key/pipe inputs, invokes RequestCloseAsync, presents its error/result and performs the admitted final Close. | Save/skip/retry policy is outside the forms. Read-only settings use for initial widgets remains; redundant device-value initialization is F3. |
| MainForm / MinimalForm | Layout, dialogs, input translation, snapshot rendering, registration input notifications, geometry/focus, window transitions, hover, tooltips and local command feedback. | Retained view responsibilities detailed below. |
| Composition root | MainForm delegates construction to HandySyncApplication and calls its Dispose before destroying views. MinimalForm borrows the shared controller. Application creates the session, persistence adapter and owned dispatcher; session finalizes operational resources. | Form constructors/disposal are composition entry/wiring points, not independent resource owners. |

## MainForm responsibility inventory

Source: [MainForm.cs](../../../src/ScriptSyncPilot.HandySync/MainForm.cs), 411 lines. Every method, constructor/event handler and nontrivial field group is covered below; widget declarations and AddRow/layout construction are grouped together.

| Responsibility and source anchor | Retained behavior and ownership judgement |
| --- | --- |
| Widget construction/layout, lines 16-46 and 205-303 | Creates editable key/pipe inputs, script display, sliders, labels, buttons, log, waveform, dialogs and tooltips; sets accessibility and layout. Presentation. |
| References and local state, lines 48-68 | Holds composition/session references, read-only startup settings/error inputs, UI registration, compact view and window-mode state. Render revision and last displayed playback position suppress obsolete/redundant rendering; they are not playback authority. IsClosing delegates to the session. Internal accessors expose the same controller/view for wiring and tests. |
| Snapshot delivery/rendering, lines 68-108 | Renders path, immutable waveform/media duration, changed playhead position, command flags, accepted slider values, health, temperature text/colors and physical-slider tooltip. Does not recompute temperature bands, readiness or installation. Avoids resetting a local waveform cursor on unrelated snapshots. UI delivery normally comes through the session dispatcher. |
| Label formatting, lines 403-411 | Offset label reads the rendered slider value; stroke label uses the snapshot including physical bounds. These reads format display text only. UpdateStrokeLabel is also used during initial widget setup. |
| Current inputs and keyboard translation, lines 110-127 | Supplies the current edited key/pipe at command invocation; routes playback shortcuts through HandyPlaybackShortcuts and Ctrl+Shift+M through the window transition. Text and range-slider focus exclusions remain input behavior. |
| Full/minimal window transition, lines 129-170 | Captures normal/RestoreBounds, state, TopMost and focus; lazily creates the compact owned window, restores saved compact location, clamps to the monitor work area and switches visibility/activation. Exit restores the captured presentation snapshot. Does not attach, disconnect, stop or reconstruct the session. |
| Construction and registration, lines 184-204 | Default and injected constructors converge on HandySyncApplication; CreateSession receives the diagnostic sink and AttachView returns the registration used by HandySyncSliderInputs. Constructor failure calls the same Dispose path. Composition wiring is allowed here. |
| Startup population and notice/load decisions, lines 205-234 | Applies waveform preferences and populates current input widgets. Also chooses settings/key-reentry notices and publishes startup status, checks the saved script's existence before loading, and duplicates initial device-value normalization. F1-F3 distinguish these residual responsibilities from ordinary widget initialization. |
| Browse and preferences dialogs, lines 236-252 and 355-372 | File picker passes its selected filename to LoadScript. Speed-color dialog combines read-only waveform data with current view preferences and applies accepted drawing preferences to the waveform control. No parsing, script mutation or settings save occurs here. |
| Buttons/sliders/activation/waveform events, lines 304-313 and 398-401 | Translate inputs to session commands, including activation-triggered refresh and absolute waveform seek. Slider values are command arguments, not accepted state; drawing control setters render snapshots without firing writes. |
| File-drop setup/adapter, lines 302 and 392-396 | Installs FunscriptFileDrop on Shown; checks local disposal/closing and forwards the path to LoadScript. MinimalForm uses this same thin adapter. File selection/replacement is not implemented in it. |
| Close event and preference gathering, lines 315-327 and 379-385 | Cancels native close until AllowClose or RequestCloseAsync permits it; gathers geometry and drawing preferences plus explicit key/pipe inputs; presents the returned settings error or calls Close. FormClosed resets only window-mode presentation. Missing compact geometry falls back to saved UI coordinates. No overwrite, retry, drain, stop or disposal decisions are made by the handler. |
| Diagnostics/error presentation, lines 336-353 and 387-390 | Log writes AppLog and asynchronously appends timestamped text when the handle/view is usable. Guards and InvalidOperationException handling tolerate late cleanup diagnostics. The injected Action<string> terminates in this form method, so it is explicitly a diagnostic sink, not a workflow host; M7.2 must assess callback dependencies with this distinction. Default settings-error presentation uses the same sink. |
| Startup status adapter, lines 374-377 | Forwards a form-selected status to session state; this is not merely label rendering. See F1. |
| Disposal, lines 172-181 | Calls application Dispose first to invalidate session delivery, then disposes compact view, registration/input binding and owned tooltip; base Form handles controls. Operational client/gate/player cleanup stays in the session; the form does not wait/pump for it. |

## MinimalForm responsibility inventory

Source: [MinimalForm.cs](../../../src/ScriptSyncPilot.HandySync/MinimalForm.cs), 249 lines, including StateCircleButton.

| Responsibility and source anchor | Retained behavior and ownership judgement |
| --- | --- |
| Borrowed references/local state, lines 7-30 and 34-36 | Borrows MainForm and the same session; stores the latest immutable snapshot, rendered revision and a view-local command-in-progress flag. Owns only controls, tooltip, hover timer and input registration. No second operational state or client owner. |
| Compact layout/accessibility, lines 9-25 and 37-77 | Creates the fixed 220 x 132 tool window, short sliders and state buttons, with DPI scaling and accessible names. Presentation. |
| Hover timer/visibility, lines 26, 46-51 and 198-202 | Runs a 100 ms UI timer while visible; pointer position relative to window bounds switches opacity between 30% and 70%. This is a presentation timer, separate from session sync/poll/debounce timers. |
| Drop and slider translation, lines 78-81 | Uses the main view's thin drop adapter; sends user-selected slider values to the shared session. No local parsing, accepted-value adoption or writes. |
| Toggle action selection, lines 82-90 | Chooses attach/detach, connect/disconnect and play/pause requests from the latest snapshot; obtains current edited pipe/key from MainForm only at invocation. Snapshot state selects intent; session commands retain actual admission and post-wait validation. |
| Window shortcuts and close routing, lines 91-109 | Escape/Ctrl+Shift+M return to full view. User X cancels compact close and returns to MainForm. Owner closing/session AllowClose permits destruction; other close reasons forward to MainForm's close path. This maps window events rather than running shutdown/save itself. |
| Registration and playback keyboard forwarding, lines 110-117 | Registers this view through HandySyncSliderInputs; uses the same HandyPlaybackShortcuts translator as full view. |
| Snapshot rendering/UI dispatch, lines 120-162 | Rejects stale/disposed delivery, caches the snapshot, marshals rendering if needed, sets accepted values, enabled states and state indicators. Local pending/closing flags suppress duplicate UI interaction; session availability remains authoritative. |
| Tooltips, lines 147-183 | Formats published values/health/state and available actions. Reads rendered Enabled/Text to describe the visible controls; these reads do not establish session facts. Avoids restarting unchanged tooltips and exposes summaries on container panels for disabled controls. |
| Local command feedback, lines 185-196 | RunCommandAsync suppresses repeated clicks in this view until its awaited command settles, then re-renders in finally. It neither serializes other views nor owns cancellation, generations or workflow errors. |
| Disposal, lines 204-214 | Disposes only hover timer, tooltip and registration/input binding, then controls through base Form. Does not dispose the shared session or application. |
| StateCircleButton, lines 217-249 | Stores the rendered active indicator, updates text/accessibility and paints the status circle, label, disabled color and focus rectangle. Pure drawing state. |

## Delegated view mechanics

- [HandySyncSliderInputs.cs](../../../src/ScriptSyncPilot.HandySync/HandySyncSliderInputs.cs) translates adjustment/visibility events into registration-scoped notifications, cancels adjustments on hide and unregisters on disposal. [DeviceSliderControl.cs](../../../src/ScriptSyncPilot.HandySync/DeviceSliderControl.cs) handles capture loss, visibility/enabled changes, keyboard thumb selection and drag cancellation. The session does not query controls to discover adjustment state.
- [HandyPlaybackShortcuts.cs](../../../src/ScriptSyncPilot.HandySync/HandyPlaybackShortcuts.cs) translates Space and arrow keys with text-entry, modifier, key-repeat and slider exclusions. It invokes the same playback commands; it contains no alternate playback implementation.
- [MinimalModeStateMachine.cs](../../../src/ScriptSyncPilot.HandySync/MinimalModeStateMachine.cs) stores only reversible window geometry/focus state. Waveform drawing/color preferences and file-drop event plumbing likewise remain view mechanics.
- [HandySyncApplication.cs](../../../src/ScriptSyncPilot.HandySync/HandySyncApplication.cs) owns composition. The retained form dependency on AppSettings is for initial inputs/notices/UI preferences, not save authority. The shared object is normalized by session creation before the form's redundant slider initialization.

## Residual boundary findings

| ID | Finding / status | Proposed follow-up |
| --- | --- | --- |
| F1 | **Open: startup application status is chosen by MainForm.** Lines 211-223 branch on load failure/key reentry, log notices and call SetStatus, which commits canonical session status. Rendering a notice is allowed; choosing and publishing application status is a residual policy exception. It is limited to startup, not a second connection/save workflow. | Have composition/session establish startup status/notice data from explicit startup facts; let the view present it. Preserve notice timing, unreadable-settings save protection and key-reentry behavior. |
| F2 | **Open: saved-script startup admission remains in MainForm.** Lines 225-228 read the path back from a textbox and use File.Exists before issuing LoadScript. Interactive browse/drop already delegate validation to the script workflow. Missing startup paths are silently retained today; blindly removing the check could change behavior. | Move the startup attempt/skip policy to session/script code with an explicit saved path and preserved missing-file behavior; keep path display in the view. |
| F3 | **Redundant presentation initialization; no independent accepted state.** Lines 229-234 clamp/normalize saved device values into controls after CreateSession already called AcceptOffset/AcceptStroke and normalized the same settings. Interactive rendering uses snapshots. This duplication is unnecessary coupling, rather than a separate write/adoption implementation. | Initialize device widgets from the initial session snapshot and retain only UI range/step configuration in the form. |

M7.1 records these findings without changing startup behavior. F1/F2 remain ownership exceptions to resolve before declaring the complete extraction finished; F3 is a cleanup candidate. The subsequent M7.2 audit is recorded below. Full integration build/tests, real mpv/Handy trial, permanent architecture wrap-up and archive/PR outcome remain their separate M7 tasks.

## M7.2 - Availability and callback boundary confirmation

Audited 2026-12-19 at starting revision `80db8c9`, clean working tree. Traced projection inputs, command entry/admission, workflow dependencies and production callback registrations. No production changes were needed. This confirms the specific availability/workflow-callback boundary; it does not close the startup findings F1-F3 above.

### Availability producers and consumers

All eleven flags originate in HandySyncSessionController.PublishViewStateCore (lines 265-296). HandySyncSessionState only deduplicates, assigns revisions and publishes the immutable projection; it does not infer facts from views.

| Flags | Session-owned inputs |
| --- | --- |
| CanConnect / CanDisconnect | IsClosing, connecting/disconnecting state and current Handy client identity |
| CanAttach / CanDetach | IsClosing, attachment/detachment in progress and current mpv identity |
| CanPlay / CanPause | Transport availability above, pending video command and the current MpvSession.IsPaused observation |
| CanEditOffset / CanEditStroke | IsClosing, disconnecting state and session-owned offset/stroke capability availability; offline editing remains available |
| CanToggleConnection / CanToggleAttachment / CanTogglePlayback | OR of the corresponding two command flags above |

Readiness in the same projection uses current selected script/client and installed revision, session readiness and lifecycle constraints. Neither readiness nor availability reads a button's Enabled/Text or a slider value/adjustment getter. Core controller, workflows, settings adapter, composition and state/dispatch contracts contain no MainForm/MinimalForm references or accesses to those control properties. The session's WinForms timers and application synchronization context are infrastructure dependencies, not form handles or control-derived facts.

The forms assign flags to Enabled. MinimalForm additionally disables buttons during its own awaited command and while closing; that local feedback never writes availability back to the session. MinimalForm tooltip reads of Enabled/Text describe rendered controls. MainForm's offset label reads its rendered slider value for formatting. Shortcut focus checks and slider thumb selection are input translation. None are availability producers.

Key/pipe textbox strings and user-selected slider values cross the boundary as explicit command arguments. They are validated/admitted in session code; they are not adopted as connection/readiness/accepted-value facts just because controls contain them. In particular, Connect/Attach commands validate current explicit inputs even when a snapshot offers the action. Playback commands recheck transport/lifecycle; queued device seek/sync paths recheck current player, pause and rate after the gate. F2's startup textbox/path check remains a documented load-attempt policy exception, not an availability calculation.

Slider adjustment uses registration-owned SetAdjusting/SetVisible notifications. Poll adoption reads that session-maintained input state, never the live control; hide/capture-loss/unregister cleanup remains in the view bindings.

### Callback/dependency trace

| Boundary | Production target and direction | Classification |
| --- | --- | --- |
| LoadScript / installation / restoration / resume | Session -> HandySyncScriptWorkflow, injected Funscript.Load, controller-owned transport operations and shared-generation playback handler | Core implementation stays outside forms. No parse/setup/restore/resume form delegates. |
| Connect / disconnect | Session -> HandySyncConnectionWorkflow -> controller preparation, capability adoption, clock/install/resume and teardown | No connection workflow callback to a form. |
| mpv events, seeks, playback, sync and device polling/writes | Session-owned MpvSession event handlers, timers, gate operations, transport clients and commits | No event forwarding, time calculation, write/adoption or stop operation implemented by forms. |
| Device client factory | Composition default creates HandyApiClient; controller invokes it after admission | Injectable dependency, not a form method. |
| Settings writer | Composition default calls AppSettings.Save; adapter combines session snapshot and explicit UI inputs | Injectable persistence dependency, not a form save/retry delegate. RequestCloseAsync owns admission, rollback and shutdown. |
| Dispatcher factory / Invoke / Notify / Post | Application context and session-owned closures | Infrastructure serialization/delivery. No Control.Invoke/BeginInvoke delegate is injected as the core dispatcher. |
| Device-stop failure reporter | Session.ReportDeviceStopFailure passed to low-level teardown | Diagnostic method in the session, not a form stop/disconnect host. |
| Snapshot callback | Session registration -> IHandySyncSessionView.OnSessionStateChanged -> form renderer | Presentation output only; state commits precede delivery. It supplies no result or workflow action. |
| Log callback | MainForm passes Log to CreateSession; session diagnostics reach AppLog and guarded asynchronous UI append | Diagnostic output is intentionally a callback into the view. It does not perform core work, choose readiness, or supply command inputs/results. This confirmation does not claim every observer/logger exception is isolated. |
| Settings error presentation | MainForm handles RequestCloseAsync's typed result and calls its configured reporter, then final Close if admitted | UI output after the session's policy decision; the reporter is not passed to the close engine. |
| Browse/drop/button/shortcut delegates | View helpers -> MainForm.OpenDroppedScript or session commands; compact view -> current main input accessors/window transitions | Input-to-command direction. The compact drop adapter is not a core-to-form workflow callback. |

No IHandy*Host, form workflow delegates or second playback implementation remain. The remaining Action/Func parameters are the dependencies/notifications above, internal state/transport closures, or view input wiring. Diagnostics and snapshot notifications still call the forms; **no core operation is delegated to a form callback**. This is an ownership confirmation, not a claim that forms receive no callbacks.

### Executed evidence

Expanded the former main-view-only control-mutation regression in [HandySyncSessionBoundaryTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncSessionBoundaryTests.cs) to seven scenarios: offline, controls disabled, stroke unavailable, paused, playing, disconnecting and closing. Each corrupts both forms' button text/enabled states, slider values/enabled states and main text inputs/status. Republish must retain the exact snapshot; a forced new status commit must preserve every other fact/availability flag. This also checks without showing either form.

Existing headless tests cover authoritative projection without registrations, connection/failure cleanup, replacement/restoration, playback ordering, close/save retry and explicit input validation. Dispatch cases verify commits without pumping or a MainForm handle, ordered delivery and cleanup after delivery ends; adjustment cases verify registered notifications and cleanup. All 146 selected cases passed, including the seven expanded cases. Commands/results and remaining integration limits are recorded in [VERIFICATION.md](VERIFICATION.md#m72-availability-and-callback-boundary-confirmation---2026-12-19).
