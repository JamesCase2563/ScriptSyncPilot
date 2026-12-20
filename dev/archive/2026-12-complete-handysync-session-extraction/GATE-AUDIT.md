# Transition/device gate ownership audit

Audited: 2026-12-18, M5.4 of [PLAN.md](PLAN.md). Source: [HandySyncSessionController.cs](../../../src/ScriptSyncPilot.HandySync/HandySyncSessionController.cs), [HandySyncScriptWorkflow.cs](../../../src/ScriptSyncPilot.HandySync/HandySyncScriptWorkflow.cs), [HandyApiClient.cs](../../../src/ScriptSyncPilot.HandySync/HandyApiClient.cs).

## Ownership and lock order

The session creates exactly one device semaphore and one transition semaphore, each with maximum count one. Neither form, focused connection workflow nor script workflow creates another owner. The script workflow borrows the session device gate. Gate disposal belongs only to DisposeAfterOperationsAsync.

Nested acquisition order is transition then device: attach may resume device playback, detach stops/restores a script, and final disposal drains both gates in that order. Device-only producers never acquire the transition gate while holding the device permit. Shutdown releases its acquired transition permit before beginning device disconnect. Connection/replacement failure cleanup starts after the failing producer's finally has released or transferred device ownership. No production reverse acquisition or semaphore wait inside a synchronous state commit was found.

## Acquisition/release map

There are four transition acquisitions and fifteen device acquisitions across the two source owners. Each row below accounts for the listed acquisition sites; temperature reads and client HTTP helpers borrow their caller's permit rather than acquiring recursively.

| Path / sites | Acquisition and admission | Release / cleanup owner |
| --- | --- | --- |
| Attach (transition, one) | Waits without lifecycle cancellation to preserve ordered transition cleanup. After acquiring, rejects closing/canceled or superseded generation before creating a player or issuing IPC. | Its finally releases the acquired permit and clears attach admission, including rejected queued work. |
| Detach (transition, one) | Same ordered wait; rejects closing/canceled lifecycle after acquisition before altering the player or issuing stop/restore work. | Its finally releases and clears detach admission. Device stop and installation borrow separate device permits sequentially. |
| Shutdown (transition, one) | Bounded WaitAsync(timeout) records transitionAcquired. A timeout never owns or releases the permit. | Conditional finally releases only on successful acquisition. Device disconnect follows after release; transition timeout shortens drain policy without abandoning ownership. |
| Final disposal (transition + device, one each) | Unbounded, uncanceled waits in transition-then-device order after lifecycle cancellation and notification invalidation. It cannot overtake a held permit or retained device request. | It consumes both acquired permits and disposes the semaphores, token source and remaining resources. It deliberately does not release disposed gates. DisposalCompleted represents this asynchronous drain; it needs no view/message pump. |
| Preparation connectivity and mode (device, two) | Lifetime-aware waits outside the owning try; current-client checks after acquisition. | Finally calls ReleaseDeviceCommandGate. A canceled wait never reaches this finally. |
| Firmware and clock sampling (device, two) | Same pattern. The clock operation keeps one permit across its 15 sequential samples. | Same retained-request-aware release. Timeout exits the operation, so dependent setup does not start. |
| Selected-script installation (device, one, focused workflow) | Linked lifetime/caller token; acquisition precedes try. Captured client/version and cancellation rechecked between stop/upload/setup. | Finally delegates to the session release helper. Cancellation before acquisition cannot release someone else's permit. |
| Position/seek resync, periodic sync, pause/rate play-stop (device, three) | Lifetime-aware acquisition inside error handling, before an inner try. Client/player/revision and pause/rate checks rerun after waiting. | Inner finally releases or transfers retained ownership exactly once. Outer failure handling owns no device permit. All producers share one playback-command generation. |
| Detach device stop (device, one) | Lifetime-aware wait before try; current-client recheck after acquisition. An admitted stop uses CancellationToken.None so caller cancellation cannot abandon physical-stop transport ownership. | Retained-request-aware finally. Shutdown cancellation while waiting unwinds detach so common teardown owns the final stop. Restoration acquires a fresh permit afterward. |
| Debounced offset/stroke writes (device, two) | Linked edit/lifetime token through delay and wait. Rechecks cancellation, current client, firmware, write-source identity and slider capability as applicable after acquiring. | Inner finally clears in-flight bookkeeping and releases/transfers ownership. Source disposal is outside that inner ownership scope; a canceled delay/wait never releases a permit. |
| Poll (device, one) | Session-dispatched client/busy admission followed by nonblocking WaitAsync(0). A busy gate clears busy admission and returns without release. Current-client checks precede requests and commits. | Only successful admission enters the owning try/finally; finally releases/transfers the captured client's permit and clears busy state. Temperature reads borrow this permit. |
| Initial capability/settings/value adoption (device, one) | Lifetime-aware wait with gateAcquired flag. Optional failures preserve documented control policy; request timeouts abort instead of proceeding alongside retained transport. | Conditional finally calls the release helper only if acquisition succeeded. |
| Disconnect drain/final stop (device, one) | Creates one uncanceled gateWait task. A caller time budget bounds waiting for it, not the semaphore task itself. | StopDisposeAndReleaseAsync awaits that same task. Null/duplicate-client paths return the acquired permit directly. Normal/deferred teardown retains ownership through final stop, actual request drain and client disposal, then releases in a finally. |

## Retained requests and deferred cleanup

ReleaseDeviceCommandGate snapshots the client's PendingRequestsCompleted. If transport/body work is still running after a public timeout/cancellation, its continuation owns the release; the caller does not release early. HandyApiClient tracks completion through actual send/read settlement, observes late failures, and completes request-drain tasks without propagating those failures. No producer starts a dependent request after a retained timeout.

Disconnect drain timeout hands the original gateWait and captured client to deferred cleanup. Stop budget expiry and hard request timeout hand the acquired permit to FinishDeferredTeardownAsync. Pending state and cleanup registration precede diagnostics. Client disposal/gate release/completed disconnect facts remain in finalizers even if diagnostics throw. Reconnect stays unavailable while teardown owns the client/gate. Final session disposal waits behind that retained ownership.

The teardown-client set rejects duplicate disposal for a client. Public repeated disconnects share the active task or return pending while deferred teardown is active. Timer callbacks and input commands use session lifecycle/client admission; cleanup does not depend on form callbacks establishing facts.

## Finding and correction

Attach/detach previously checked lifecycle at command admission but entered their transition body unconditionally after waiting. A queued attach could create a player/change status after close admission, and a queued detach could dispose/reset the player after shutdown had taken ownership. Attach also postponed its generation check until after IPC attachment.

Both paths now recheck closing/cancellation immediately after acquiring the transition permit; attach also rejects an obsolete transition generation there. They still enter their owning finally, so admission and permit cleanup remain balanced. Ordered uncanceled transition waits and bounded shutdown/disposal policy are retained.

## Evidence and limits

[HandySyncGateOwnershipTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncGateOwnershipTests.cs) adds thirteen cases: queued attach/detach cancellation, superseding detach, nine canceled device-wait producers, and disposal behind both held permits. All use headless session state and controlled transports; no physical device or real mpv trial is implied.

Existing DeviceControlPollingTests, HandyApiTimeoutTests, HandySyncConnectionStateTests, HandySyncConnectionWorkflowTests, HandySyncScriptWorkflowTests and session-boundary cases cover busy/overlapping polls, edit debounce/cancellation, repeated disconnect, drain/stop/hard request timeouts, cancellation-ignoring transport, stale work, failed diagnostics, stop-before-dispose and cleanup after UI disposal. Actual run results are in [VERIFICATION.md](VERIFICATION.md). M5.5 remains the explicit end-to-end playback regression checklist.
