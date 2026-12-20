# HandySync behavior before ownership changes

Recorded: 2026-12-13, against production code at `053a390a7d31508af1c06676c0b559886a52da4e`.

Purpose: establish the observable behavior that extraction must preserve, and identify existing inconsistencies that need an explicit migration decision. Production code is unchanged. Evidence combines source inspection, existing tests and ten new regression cases in [HandySyncWorkflowCharacterizationTests.cs](../../../src/tests/ScriptSyncPilot.FunscriptEditor.Tests/HandySyncWorkflowCharacterizationTests.cs).

This is the M1 historical baseline. The subsequent M2 session projection intentionally corrects the pending-disconnect discrepancy described below: both views now disable editing until teardown completes. Its regression test is renamed PendingDisconnectDisablesBothViewsUntilTeardownCompletes. Test setup now supplies session values and installed-script facts instead of removed MainForm fields; the original observations here remain the comparison point.

Execution evidence and commands are in [VERIFICATION.md](VERIFICATION.md). The cases below are automated with local controls, temporary files and fake HTTP transports; no physical device or external service was used.

## Offline slider availability and values

| Situation | Current behavior | Evidence |
| --- | --- | --- |
| Fresh startup without a device | Both sliders are enabled, including in compact mode. Settings seed the displayed values; offset display is clamped and stroke display normalized at initialization | Source: MainForm field initialization/constructor; new OfflineSlidersRemainEditableAndUpdateSharedValuesWithoutDeviceWork tests both views with valid saved values |
| Edit while offline | Keyboard edits update settings, main controls and the shared snapshot. Compact edits use the same accepted-value path. No client is constructed or debounced write scheduled | New offline test, full and compact cases: offset 140→150 ms, stroke 20–80→21–80% |
| Successful device value reads on connection | Device values replace local/saved values without sending those saved values back. Controls remain disabled until initial adoption completes | Existing ConnectAdoptsDeviceValuesWithoutWritingSavedValuesBack and DeviceSlidersStayDisabledUntilInitialReadsAreAdopted |
| Unsupported firmware or absent/unknown slider capability | Connection preparation/capability reads can disable relevant controls. HSSP connection policy and offset/stroke capability policy are distinct | Existing firmware/slider tests; source preparation and capability handling |
| Completed disconnect | Both sliders become editable offline, even if the previous device did not support controls or had no slider. Current percentages are retained; physical millimetres, tooltips and temperature are reset | Existing DisconnectClearsDeviceSpecificStrokeDetails, all three capability cases |
| Pending deferred disconnect | MainForm sliders are re-enabled by disconnect presentation, but the snapshot has CanEditOffset/Stroke=false while HandyDisconnecting=true, so compact sliders remain disabled. Reconnect is unavailable. Once teardown finishes, both views allow editing | New PendingDisconnectReenablesMainSlidersButPublishedAvailabilityDisablesMinimalSliders holds the device gate past a short injected drain deadline, then releases it and verifies recovery |

The pending-disconnect discrepancy is a known inconsistency, not a desired multi-view contract. The new test deliberately records the baseline; M2 should replace its divergent expectation with consistent rendering from the chosen session admission rule and document that intentional correction. Do not accidentally interpret Enabled on either form as the authority.

Startup clamp/normalization is a display operation; this inspection does not establish that every malformed settings combination is immediately written back. Existing conversion/normalization tests remain the authority for numeric rules.

## Script selection and setup failures

There are two different failure boundaries:

| Boundary | Current result | Evidence |
| --- | --- | --- |
| Missing file, invalid JSON or valid JSON with no actions | Retain the previous script object, path and selection revision; log a fixed file-load failure without including the local path. No replacement/setup is started | New RejectedSelectionPreservesScriptPathAndRevision (missing/empty/malformed); existing InvalidScriptFailureKeepsCurrentScriptAndDoesNotLogLocalPath |
| Valid selection | Commit the selected object/path, update waveform and increment ScriptVersion. A ready device starts replacement asynchronously; not-ready selection does not independently launch ReSetupScriptAsync | Source: MainForm.LoadScript; existing drops and setup-ordering tests |
| New selection during upload/setup | Installation rechecks the selected script/revision and converges on the newest selection. A superseded setup is stopped before the latest script is installed | Existing ScriptSelectionChangesDuringUpload_OnlySetsUpLatestSelectedScript and ScriptSelectionChangesDuringSetup_StopsOldSetupBeforeInstallingLatestScript |
| Replacement upload or HSSP setup fails | Keep the newly accepted file/path/revision. Clear readiness, disconnect and clear installed-client/version state; reconnect becomes available after cleanup. Log "Could not push new script to device". Do not resume playback of the old script | New FailedReplacementKeepsNewSelectionButDisconnectsAndClearsReadiness (upload/setup). The upload failure sends no setup; setup failure attempts setup once; neither sends play |
| Initial connection upload times out | Do not send dependent setup/play or leave readiness true | Existing UploadTimeout_DoesNotSendHsspSetupOrPlay_AndDoesNotLeaveHsspReady |
| Firmware read times out during connection | Abort before mode/upload/setup/play | Existing FirmwareReadTimeout_AbortsConnectBeforeModeUploadSetupOrPlay |
| Resume fails after newer playback work has queued | Its late failure must not invalidate the newer controller sync/readiness | Existing FailedWorkflowResumeDoesNotInvalidateNewerControllerSync, both connection and replacement variants |

Preserving the previous selection applies to file rejection. It does not mean rolling back a successfully selected script when device setup later fails. Preserve this distinction when splitting parsing, selection and installation ownership.

The replacement failure tests start from an injected installed/ready client and exercise the production LoadScript→ReSetupScriptAsync→installation→disconnect route. They do not establish a real hardware installation. Detailed detach-restoration readiness and pause/rate gate rules remain covered by the boundary tests inventoried separately.

## Edited connection inputs

| Situation | Current result | Evidence |
| --- | --- | --- |
| Saved keys exist | Input initially contains the first saved key. Removing the first promotes the next; removing the last leaves no active key | Existing FirstKeyConnectionTests |
| User edits the key | Current textbox value, trimmed for connection, is passed to client creation and the X-Connection-Key request header. Connection does not silently substitute a saved key | Existing EditedInput_RemainsConnectionSourceAndUpdatesOnlyFirstOnSave and manual-entry case |
| User clears a previously saved key to whitespace | Reject connection before constructing a client; show "Connection key required" and allow retry. The existing saved entry remains unchanged at this point | New ClearingSavedConnectionInputRejectsConnectWithoutFallingBackToSavedKey |
| No valid script is selected | Reject connection before constructing a client and report "Funscript required" | Existing ConnectPrerequisiteFailureIsReportedInline |
| Close collects edited inputs | In-memory settings receive the current textbox strings before Save is called; this includes untrimmed key text. Device values come from current main sliders | New SaveFailureLeavesConnectedSessionAndTimersAliveThenRetryStopsAndClosesOnce asserts collected key/pipe/offset even on save failure; source closing handler |
| Edited pipe used for attachment | Playback host reads the current trimmed pipe input; edits are not read from a stale saved-settings copy | Source inspection of IHandyPlaybackHost.MpvPipe and controller.AttachMpvAsync; no new live-pipe trial |

FirstKeyConnectionTests also verifies serialization updates the first key while preserving entry IDs/order and the remaining key. That persistence case assigns the edited value into settings explicitly; it should not be mistaken for an end-to-end successful form-close save. The new close test covers collection and admission using injected save callbacks, while existing storage tests cover actual protection/atomic file persistence.

## Close and save failure

The MainForm close handler first cancels the window close, reserves closing, copies editable/session/UI preference values into settings, then attempts saving. Lifetime cancellation and device teardown occur only after that step succeeds (or the existing load-error skip-save path applies).

| Situation | Current result | Evidence |
| --- | --- | --- |
| Settings save fails | Cancel close, reset IsClosing before reporting the error, keep form and lifetime alive, permit another close attempt. Collected settings values remain in memory; there is no rollback of that collection | Existing FormSaveFailure_CancelsClosingAndAllowsRetryWithoutStartingShutdown; new connected-session save/retry case |
| Save fails with a connected device | Keep the same current client and readiness, leave sync/poll timers running, send no stop/request as part of the failed close | New SaveFailureLeavesConnectedSessionAndTimersAliveThenRetryStopsAndClosesOnce |
| Next close saves successfully | Proceed through shutdown and final disposal; the connected test observes two save attempts, one error and one device stop | Same new save/retry test, using an injected installed client and stop transport |
| Save fails while compact mode is active | Keep compact mode visible and usable; a later successful retry closes both windows | Existing FailedSettingsSaveKeepsMinimalModeUsableForRetry |
| Startup used fallback settings after a load error | Skip save to avoid replacing the unreadable settings file, and allow shutdown. The load error is visible inline | Existing StartupSettingsErrorIsVisibleAndDefaultsAreNotSavedOnClose |
| Compact X | Return to MainForm and retain the shared session. MainForm close while compact closes the app through shared shutdown and saves once | Existing ClosingMinimalViewReturnsToMainAndPreservesSession and ClosingMainWhileMinimalUsesSharedShutdownAndSavesOnce |

The source handler suppresses another close attempt while IsClosing is true, and controller shutdown/teardown tasks are shared/idempotent. Bounded/deferred transport cleanup and stop-before-dispose remain requirements; the existing baseline suite covers their detailed timing scenarios. This focused run does not replace that suite with a physical-stop guarantee.

## Migration implications

- Model accepted offline values separately from device-confirmed values and capability/readiness state. Connecting adopts actual device values without an automatic write-back of offline preferences.
- Preserve atomic file rejection, selection revision checks, failed-install disconnect and single-generation resume ordering.
- Capture edited command inputs explicitly, including intentionally empty input. Keep connection trimming separate from settings collection/persistence rules.
- Preserve save-before-cancellation, error reporting after admission is restored, and retry without losing the current session. A save failure may update in-memory settings while leaving the saved file untouched.
- Resolve the pending-disconnect view discrepancy explicitly in M2; it is the one observed availability inconsistency identified by this characterization.

M1 characterization is complete. The document and new tests capture current ownership-dependent behavior before extraction; all implementation milestones remain pending.
