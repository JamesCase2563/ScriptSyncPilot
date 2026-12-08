# Add a Video Filmstrip to the Timeline — Verification

**Issue** · [#78 — Add a Video Filmstrip to the Timeline](https://github.com/JamesCase2563/ScriptSyncPilot/issues/78)

**Status** · Implemented; representative-media baseline recorded; manual acceptance verification is pending.

## Acceptance checks

- [ ] A filmstrip is visible beside the timeline and remains timestamp-aligned with the script track during zoom and horizontal scrolling.
- [ ] Thumbnails are sampled on demand for the visible range rather than decoding the entire movie up front.
- [ ] Cache size, in-flight work, and image ownership are bounded during repeated scrolling and zooming.
- [ ] Duplicate visible-range requests are coalesced, and stale results cannot appear after media/session/range replacement.
- [ ] Selecting a thumbnail identifies an unambiguous timestamp and navigates mpv through the existing session path.
- [ ] Selection behavior is correct while paused and playing, and does not unexpectedly create or modify script actions.
- [ ] Detach, reattach, media replacement, unavailable media, extraction failure, cancellation, and editor close leave no stale frame or leaked image state.
- [ ] Existing points, playhead, value bar, scrollbar, zoom, keyboard shortcuts, undo/redo, selection, and dirty state remain correct.
- [ ] Long media and rapid zoom/scroll remain responsive enough for normal authoring; any accepted limitations are recorded.

## Focused automated tests

- [ ] Frame request contract and timestamp normalization.
- [ ] Cache hit, eviction, bounded capacity, and bitmap disposal.
- [ ] Request coalescing, cancellation, stale-generation suppression, and failure recovery.
- [ ] Timeline coordinate alignment through zoom, scroll, duration updates, and media replacement.
- [ ] Frame selection behavior and pause/seek command ordering.
- [ ] No script/history/dirty-state mutation from browsing or selecting a frame.
- [ ] Native focus and keyboard behavior outside the timeline remains unchanged.

## Manual smoke test

Use FunscriptEditor on Windows with mpv, a local video with visible motion changes, and a script containing several points.

1. Open the video and confirm thumbnails appear without requiring playback to start.
2. Zoom and scroll across the timeline; confirm thumbnails stay aligned with time and do not drift from the playhead or script points.
3. Select thumbnails while paused and playing; confirm the selected timestamp is clear and mpv navigates as documented.
4. Confirm selecting/browsing frames does not create points, alter existing actions, change undo/redo, or dirty the script.
5. Test a missing/unavailable video, extraction failure, detach/reattach, media replacement, and editor close while thumbnails are loading.
6. Exercise a long video and rapid zoom/scroll; record responsiveness, cache behavior, and any visible loading or frame gaps.

## M1 benchmark verification

- **Run:** 2026-12-03; one cold run per span using a generated 5-second, 320x240, 30 fps MPEG-4 clip; this validates the harness only and is not a representative-media baseline.
- **Environment:** Windows 10.0.26300; .NET 10.0.15 x64; 20 logical processors; FFmpeg 2026-09-17 git build.
- **0.5-second span:** 10/10 frames; 220.9 ms cold completion; 57.2 ms to first frame-ready thumbnail; 10 process starts; max concurrency 2; 31.7 ms p95 decoded-PTS error; warm cache under 1 ms with 10/10 hits.
- **1-second span:** 10/10 frames; 211.9 ms cold completion; 48.9 ms to first frame-ready thumbnail; 10 process starts; max concurrency 2; 30.0 ms p95 decoded-PTS error; warm cache under 1 ms with 10/10 hits.
- **Rapid range changes:** two of three batches were superseded and four requests cancelled; final range completed 9/9 frames in 201.6 ms; max concurrency 2; no extraction failures.
- **Outcome:** The harness captured timings, bounded process concurrency, cache behavior, cancellation, and decoded PTS within one 30 fps frame for this fixture.
- **720p reference media:** Five cold runs per span on a 1280x720, 24 fps H.264 clip completed in p50/p95 403.7/421.0 ms (0.5 s span) and 436.0/442.3 ms (1 s span); time-to-first p95 was 98.7 ms and 78.8 ms. All 100 requested frames succeeded and max concurrency was 2.
- **High-resolution reference media:** Five cold runs per span on a 3840x1080, 24 fps H.264 clip completed in p50/p95 887.8/3,677.3 ms (0.5 s span) and 886.8/1,040.3 ms (1 s span); time-to-first p95 was 1,913.9 ms and 167.6 ms. All 95 requested frames succeeded, max concurrency was 2, and PTS error p95 was 38.3 ms (less than one 24 fps frame, 41.7 ms).
- **Stability note:** One initial 720p run recorded a 91.9-second p95 completion outlier on the 0.5-second span; it was not reproduced in a second five-run sample (421.0 ms p95), and is retained as an unexplained environment/run anomaly.
- **Baseline target:** For the high-resolution reference, p95 time-to-first is at most 500 ms, p95 range completion is at most 1,000 ms for the 0.5-second span and 800 ms for the 1-second span. For the 720p reference, p95 range completion must not exceed 450 ms. All requested frames must succeed, PTS error must remain within one source frame, and extraction concurrency must remain at most 2.
- **Raw reports:** `M1_BASELINE_720P_REPORT.md`, `M1_BASELINE_720P_REPEAT_REPORT.md`, and `M1_BASELINE_4K_SBS_REPORT.md`; reports omit the media file names and paths.

## M2 range-prototype comparison

- **Run:** 2026-12-04; five baseline and prototype runs for each 0.5-second and 1-second viewport on the same 1280x720 and 3840x1080, 24 fps H.264 reference media. The prototype uses one bounded FFmpeg process per range, and first-frame timing ends after the decoded `FilmstripFrame` is cached; UI paint/display is excluded.
- **3840x1080:** Baseline/prototype p95 range completion was 939.0/197.1 ms (0.5 s) and 868.5/195.0 ms (1 s). All 95 requested frames decoded across five runs per span; there were five prototype process starts per span and no failures. PTS error p95 was 38.3 ms.
- **1280x720:** Baseline/prototype p95 range completion was 428.9/91.7 ms (0.5 s) and 430.3/127.4 ms (1 s). All 100 requested frames decoded across five runs per span; there were five prototype process starts per span and no failures. PTS error p95 was 38.3 ms and 40.0 ms, respectively.
- **Outcome:** The prototype materially improves measured range completion on both reference clips and meets the M1 latency targets. Every emitted frame had a corresponding source PTS and the p95 timestamp error remained below one 24 fps frame (41.7 ms). Representative output was inspected visually in the editor and no stale or misplaced frames were observed. Focused automated prototype tests now cover cancellation cleanup, malformed/truncated and short output handling, and repeat-run frame/PTS ordering; editor integration remains pending.
- **Focused automated validation (2026-12-05):** `dotnet test src\tests\ScriptSyncPilot.FunscriptEditor.Tests\ScriptSyncPilot.FunscriptEditor.Tests.csproj --configuration Release --filter "FullyQualifiedName~RangeExtractionPrototypeTests" --verbosity minimal` passed 5/5 tests. Tests use an injected fake process for deterministic cancellation and malformed/short-output behavior, without timing assertions.
- **Reports:** `M2_PROTOTYPE_4K_REPORT.md` and `M2_PROTOTYPE_720P_REPORT.md`; report metadata omits media paths and file names.

## M3.2 bounded viewport scheduling

- **Focused validation (2026-12-06):** The scheduler test group passed 11/11 tests. The scheduler now coalesces samples by source, timestamp, interval, and presentation mode (ignoring obsolete range-generation metadata), caps the queued batch at 64 requests before creating task objects, limits active extraction through the existing concurrency gate, and cancels the previous batch when a newer viewport is scheduled.
- **Combined validation:** Scheduler, range-prototype, and filmstrip-control focused tests passed 27/27 in one test host; no hang or stale-result failure was observed.

## M3.3 source and range generation publication

- **Focused validation (2026-12-06):** Release filmstrip lifecycle, scheduler, and control tests passed 25/25. The active lifecycle now tracks both source identity and range generation. Cache publication and failure publication re-check that identity, and queued WinForms publication delegates re-check it again on the control thread before accepting or retaining a late result.

## M3.4 decoded frame identity

- **Focused validation (2026-12-06):** Release worker, scheduler, and lifecycle tests passed 16/16. FFmpeg extraction now enables `showinfo`, requires a finite non-negative decoded `pts_time`, parses the decoder frame number when reported, and stores those values on `FilmstripFrame`. The requested seek timestamp is retained only as `RequestedTimestampSeconds`; it is no longer used as the displayed frame timestamp.

## M3.5 resource bounds and ownership

- **Focused validation (2026-12-06):** Release presentation, cache, worker, and control tests passed 26/26. FFmpeg presentation output remains fixed at 130×73, the cache enforces both entry and byte budgets, and lease references defer bitmap disposal until the final lease is released, including eviction, replacement, clear, and cache disposal paths.

## M3.6 non-blocking failure and cancellation

- **Focused validation (2026-12-06):** Release scheduler, worker, lifecycle, and control tests passed 28/28. Superseded viewport work is cancelled through the scheduler token, FFmpeg cancellation kills/drains the process asynchronously with bounded cleanup, per-frame extraction failures are converted to filmstrip failure state, and the debounced `MainForm` request remains fire-and-forget so timeline editing and playback are not awaited by thumbnail extraction.

## M3.7 baseline preservation

- **Verification (2026-12-06):** The existing process-per-frame `FfmpegFrameWorker` path remains the active comparison baseline. Its benchmark reports, focused tests, conservative 64-request cap, bounded scheduler, and cancellation/error handling remain retained. The range-extraction prototype remains available for comparison and has not replaced the baseline before Milestone 5 verification.

## M4.1 frame metadata and output validation

- **Focused validation (2026-12-06):** Release scheduler, range-prototype, worker, and presentation tests passed 25/25. Coverage now verifies decoded PTS/frame-index association separate from the requested seek timestamp, ordered and in-range frame metadata, fixed 130×73 dimensions, malformed/truncated BMP rejection, and unexpected-dimension cleanup.

## M4.2 cancellation and lifecycle replacement

- **Focused validation (2026-12-06):** Release scheduler, lifecycle, range-prototype, and worker tests passed 26/26. Coverage verifies cancellation during active extraction, rapid viewport replacement, source reset invalidation, and idempotent scheduler disposal while active work is being cancelled.

## M4.3 stale publication suppression

- **Focused validation (2026-12-06):** Release control, scheduler, lifecycle, and range-prototype tests passed 36/36. Coverage verifies stale scheduler callbacks are rejected after viewport replacement, source/range lifecycle generations invalidate older work, and the control publication boundary rejects stale media/range results without retaining their leases.

## M4.4 bounded work and eviction ownership

- **Focused validation (2026-12-06):** Release scheduler, cache, and control tests passed 35/35. Coverage verifies the 64-request queue cap, active extraction concurrency limit, entry-count and byte-budget eviction, LRU behavior, and lease-safe bitmap disposal when an evicted frame is still being displayed.

## M4.5 deterministic unit tests

- **Focused validation (2026-12-06):** Release filmstrip scheduler, range-prototype, cache, and control tests passed 41/41. Removed machine-speed timeout assertions from the focused tests; synchronization now waits on explicit task completion/cancellation signals, while behavior is asserted through state, ordering, bounds, and disposal results.

## M5 baseline comparison

- **Run:** 2026-12-06; five cold runs per viewport span using the same machine, FFmpeg build, cache capacity, maximum concurrency, and media for the current process-per-frame baseline and the one-process visible-range candidate. Warm-cache and rapid-range cancellation scenarios were also measured.
- **Environment:** Windows 10.0.26300; .NET 10.0.15 x64; 20 logical processors; FFmpeg 2026-09-17 git build.
- **720p SBS AVI:** Baseline p95 completion was 301.6 ms (0.5 s) and 336.1 ms (1 s); candidate p95 completion was 60.6 ms and 136.2 ms. Candidate p95 first-frame timing was 41.3 ms and 114.7 ms. Candidate decoded-PTS p95 error was 40.0 ms for both spans, with 90/90 frames decoded and no failures. Process starts fell from 45/45 to 5/5 per span; peak concurrency remained bounded at 2.
- **2160p normal MP4:** Baseline p95 completion was 1,425.1 ms (0.5 s) and 1,526.5 ms (1 s); candidate p95 completion was 285.8 ms and 435.1 ms. Candidate p95 first-frame timing was 196.6 ms and 330.6 ms. Candidate decoded-PTS p95 error was 31.7 ms and 30.0 ms, with 100/100 frames decoded per span and no failures. Process starts fell from 50/50 to 5/5 per span; peak concurrency remained bounded at 2.
- **Warm cache:** Both paths returned all requested thumbnails without new FFmpeg process starts.
- **Rapid range changes:** Superseded work was cancelled, stale frames discarded, and the final range completed without failures in both reports.
- **Outcome:** The candidate materially improves range completion and meets the Milestone 1 latency targets on the supplied 720p SBS and 2160p reference media. PTS accuracy, frame success, cancellation, and concurrency bounds did not regress.
- **Limitation:** The candidate remains benchmark-only; the editor still uses the retained process-per-frame baseline. Therefore the baseline/fallback path is intentionally not removed until editor integration and end-to-end verification are complete.
- **Reports:** `M5_COMPARISON_720P_SBS_REPORT.md` and `M5_COMPARISON_2160P_REPORT.md`.

## Commands and results

Run from the repository root after implementation:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --configuration Release --filter "FullyQualifiedName~Filmstrip|FullyQualifiedName~Timeline" --verbosity minimal
dotnet build src/ScriptSyncPilot.slnx --configuration Release --verbosity minimal
dotnet test src/ScriptSyncPilot.slnx --configuration Release --no-build --blame-hang-timeout 2m --verbosity minimal
git diff --check
```

Record test counts, Windows/.NET/mpv versions, media/container details, extraction strategy, manual results, performance observations, and unresolved limitations here.

## M6.1 editor-facing range extraction

- **Focused validation (2026-12-07):** Release `RangeExtractionPrototypeTests` passed 9/9. Added `ExtractFramesAsync`, which returns owned decoded `FilmstripFrame` instances with verified PTS/frame identity and a per-request `RangeExtractionFrameResult` containing either the frame or a failure description. The benchmark `RunAsync` metrics path remains available for comparison; pipeline/control wiring is M6.2.

## M6.2 editor pipeline integration

- **Focused validation (2026-12-08):** Release filmstrip tests passed 46/46. `FilmstripFramePipeline` now schedules one bounded range extraction per viewport batch, restores already cached frames, inserts returned frames into the shared byte/entry-bounded cache, acquires leases for `FilmstripControl`, and disposes stale or rejected frames. Source and range generations are checked before extraction, cache publication, failure publication, and queued UI publication. The existing scheduler cancellation path cancels superseded range batches and editor requests remain asynchronous/non-blocking.

## M6.3 integrated range correctness

- **Focused validation (2026-12-08):** Release filmstrip tests passed 46/46. Range extraction continues to reject malformed/truncated output and unexpected dimensions, applies the requested SBS crop before 130×73 scaling, uses process cleanup on failure/cancellation, and preserves media replacement/range generation checks. Returned frames retain decoded PTS/frame identity while `RequestedTimestampSeconds` remains separate, so frame selection uses the exact decoded timestamp rather than the seek estimate.

## M6.4 editor integration tests

- **Focused validation (2026-12-08):** Release filmstrip tests passed 47/47. Added an injectable range-process factory for deterministic pipeline tests and verified range publication, shared cache ownership/lease acquisition, bounded failure publication, cached-frame reuse, rapid replacement/cancellation behavior, source reset, and disposal. Production construction continues to use the real FFmpeg process factory.

## M6.5 editor-path comparison and verification

- **Release build (2026-12-08):** `dotnet build src/ScriptSyncPilot.slnx --configuration Release --no-restore -m:1 --verbosity minimal` succeeded with 0 warnings and 0 errors.
- **Complete Release suite (2026-12-08):** Common passed 100/100; editor passed 358 with 2 expected skips (the optional slow-FFmpeg fixture and the opt-in media comparison when its environment variable is unset). Total: 458 passed, 2 skipped, 0 failed; no hang dump or aborted host.
- **Manual editor smoke test:** After the initial-range trigger fix, the Release editor loaded the supplied `big_buck_bunny_720p_stereo.avi` and displayed thumbnails without mpv attached. The editor remained responsive.
- **Opt-in editor-path comparison:** Added `FilmstripEditorPathIntegrationTests`, enabled with `SCRIPT_SYNC_PILOT_FILMSTRIP_MEDIA` set to the reference AVI. It drives the integrated `FilmstripFramePipeline` and `FilmstripControl`, compares against the process-per-frame worker/cache path, and records first-ready and full-range timings over five cold runs plus a warm repeat for each span. The test passed with 3 frames per range.
  - At 0.5 seconds, baseline first-ready/range p50/p95 were 47.1/84.8 ms and 140.5/146.7 ms; integrated range was 141.6/151.7 ms and 157.3/167.4 ms.
  - At 1.0 second, baseline first-ready/range p50/p95 were 47.1/59.3 ms and 140.0/140.6 ms; integrated range was 141.3/143.3 ms and 156.4/158.5 ms.
  - Baseline started 3 FFmpeg processes per range (peak concurrency 2); integrated range extraction started 1 (peak 1). Decoded PTS error was 0.0 ms p95, within one 24 fps frame. Both paths held 3 cache entries / 113,880 bytes; reset cleared the cache and disposed every frame lease. Warm integrated requests completed in 0.2–0.7 ms with no additional process starts. The editor process working-set delta after the run was 0.0 MiB (post-run observation, not a peak-memory measurement).
  - The integrated path meets the existing 720p p95 range-completion target of 450 ms. Its median first-ready and range times are modestly slower than this 3-frame baseline, so the M5 benchmark speedup is not claimed for this editor-path scenario. An initial run had a 4.6-second baseline p95 outlier at 0.5 seconds; two subsequent five-run samples did not reproduce it.
- **Test-host remediation:** The aggregate hang was resolved by removing WinForms synchronization-context capture from async scheduler/range test continuations and avoiding concurrent GDI bitmap construction in the cache stress test. The complete Release suite now finishes normally.
- **Outcome:** M6.5 verification is complete. Keep M6.6 open: this change records the comparison and does not remove the process-per-frame baseline.

## M6.5 blocker fixes

- **Editor request trigger (2026-12-08):** Opening a video now schedules the initial visible-range request immediately. Previously this happened only after an mpv duration event, so a thumbnail-only editor session could remain in `Thumbnails: loading` forever while detached. The request remains asynchronous and uses the existing generation/cancellation path.
- **FFmpeg cancellation hardening:** Worker processes now receive `-nostdin`, preventing a replaced/missing media request from waiting for console input during cancellation or failure cleanup.
- **Test-host stability:** The optional slow FFmpeg cancellation test now reports Inconclusive when its deliberately slow fixture is absent instead of launching FFmpeg with a nonexistent path. The concurrent cache test now creates GDI bitmaps serially and retains concurrency for cache operations, avoiding a platform-level `System.Drawing` construction race.
- **Validation:** The optional slow-decode test skips only when its fixture is absent, and the cache stress test keeps GDI bitmap creation on the test thread. Async scheduler/range test continuations use `ConfigureAwait(false)` to avoid deadlocking on the WinForms synchronization context. The post-fix manual editor smoke test passed with the supplied AVI and no mpv attached. The later full Release run passed 458 tests with 2 expected skips; editor-path metrics and lease cleanup are recorded above.

## M6.6 baseline retirement

- **Implementation:** Removed the process-per-frame `FfmpegFrameWorker` and its comparison tests from active source and test projects. The active editor path is now the bounded one-process range extraction pipeline.
- **Retained archive:** The retired worker, focused worker tests, editor comparison test, and benchmark tool are preserved at `dev/archive/add-a-video-filmstrip-to-the-timeline/process-per-frame-baseline/`, outside the Visual Studio solution and project graph.
- **Compatibility retained:** Decoded `showinfo` metadata parsing and presentation-mode filter definitions remain in the active editor as small shared helpers because the integrated range extractor still requires them; no per-frame process execution remains in active production code.
- **Verification:** Release build and complete Release tests passed after retirement; M6.6 is complete. The archive is for historical comparison/rollback and is not compiled by the solution.
