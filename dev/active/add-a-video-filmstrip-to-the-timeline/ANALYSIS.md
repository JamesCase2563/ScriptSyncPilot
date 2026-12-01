# Filmstrip Stall Analysis

**Status:** Recheck complete

## Summary

The branch has a real startup/zoom stall risk in the extraction hot path. The app can schedule one FFmpeg process per second of the visible media range, without a request cap or debounce. That is especially expensive at zoom-to-fit, where a long media/script duration can turn one zoom or startup change into thousands of requests. The implementation also does not yet match several structural decisions already recorded in the design: it creates a process per frame instead of using a persistent worker, does not bound cache memory by bytes, and does not fully isolate/cancel media replacement and FFmpeg process cancellation.

## Findings

### 1. Zoom-to-fit and startup can enqueue an unbounded request storm

**Severity:** High

- `src/ScriptSyncPilot.FunscriptEditor/MainForm.cs:252-268`
- `src/ScriptSyncPilot.FunscriptEditor/FilmstripFrameRequestScheduler.cs:78-113`
- `src/ScriptSyncPilot.FunscriptEditor/FilmstripFrameRequestScheduler.cs:129-202`
- `src/ScriptSyncPilot.FunscriptEditor/TimelineControl.cs:454-460`
- `src/ScriptSyncPilot.FunscriptEditor/TimelineControl.cs:468-493`

`RequestFilmstripVisibleRange()` always uses a fixed 1-second sample interval. It has no maximum frame/request count. `PlanVisibleRange()` emits one request for every bucket from the start to the end of the range. Because zoom-to-fit makes the visible range the full media duration, a long video or script can produce thousands or tens of thousands of requests.

The timeline calls `ViewChanged` from `ReclampZoom`, `SetZoom`, `ZoomAt`, and scroll handling. The same visible range can therefore be scheduled repeatedly during startup, duration changes, script loading, zooming, and scrolling. `ScheduleAsync()` cancels the prior batch, but then starts the new batch immediately. It does not coalesce UI-thread calls over a short interval or impose a strict range/frame budget.

`FilmstripFramePipeline.RequestVisibleRangeAsync()` marks every planned request as loading before scheduling it. At 1,024 states, `SetFrameState()` also searches/evicts the most distant state with a distance sort. This happens repeatedly on the UI thread and compounds the stall.

**Fix direction:** Derive sample density from tile width and timeline visible width, not a fixed 1-second interval. Add a strict `MaximumFrames`/`MaximumRequests` per visible range, prioritize the visible region, debounce rapid ranges, and prefetch boundedly. Mark only a capped set of loading states or update them incrementally.

#### Proposed solution

Use a fixed 130px tile width to derive the request interval from the current timeline transform. Apply a conservative hard maximum of 64 requests per range while the fallback process-per-frame worker exists; raise that only after the persistent worker is verified. Debounce viewport changes by approximately 75ms and cancel the previous debounce/request generation before planning a new range. Make the planner yield visible requests directly, stop at the cap, then add only a small bounded prefetch set. Mark loading only for the yielded requests, and replace distance-sorted state eviction with a bounded queue/set update so the UI thread does not sort on every frame.

**Comment:** 256 may still be too expensive with process-per-frame extraction because the limit counts requests, not active FFmpeg processes or wall-clock cost. The 75ms debounce should therefore be a UI coalescing layer, not a substitute for a hard frame budget. The implementation should also avoid creating a full `PlanVisibleRange` array before applying the cap.

**Status:** Fixed

**Review comment:** The implementation now uses a 75ms viewport debounce, derives sample density from tile width, applies a 64-request visible-range cap plus an 8-request prefetch budget, and stops planner enumeration at the cap. Loading-state updates are bounded and state eviction now uses FIFO queues instead of sorting every eviction. Focused planner/scheduler tests and the large-range bounds should be retained as regression coverage.

### 2. FFmpeg is launched once per frame, contrary to the persistent-worker design

**Severity:** High

- `src/ScriptSyncPilot.FunscriptEditor/FfmpegFrameWorker.cs:14-53`
- `src/ScriptSyncPilot.FunscriptEditor/FilmstripFramePipeline.cs:19-51`
- `dev/active/add-a-video-filmstrip-to-the-timeline/DESIGN.md`

`FfmpegFrameWorker.ExtractAsync()` starts a new `Process` for every thumbnail. `RequestVisibleRangeAsync()` replaces `_worker` on every call, so there is no persistent FFmpeg process. Under fast zoom or scrolling, two concurrent callbacks can launch FFmpeg subprocesses, and a large request range can queue many additional processes.

This contradicts the accepted design decision and makes startup/zoom especially sensitive to process creation, decoder startup, and seeking cost.

**Fix direction:** Implement the persistent worker protocol described by the design or, if retaining per-frame processes as a short-term fallback, impose a hard batch/frame limit and a bounded debounce. Do not advertise persistent-worker behavior that is not implemented.

#### Proposed solution

Implement one long-lived FFmpeg worker per media source using a request channel and a single worker process. Send bounded timestamp requests to that worker and return decoded frames with their exact PTS/frame metadata. Restart the worker only when media, presentation mode, or FFmpeg configuration changes. Do not combine this rollout with a large fallback batch: until the protocol has media replacement, cancellation, malformed-output, restart, and PTS tests, retain the current process-per-frame implementation behind the conservative 64-request cap and a clearly temporary fallback flag.

**Comment:** This is the preferred end-state but it changes the extraction protocol and verification scope substantially. It must not be combined with the 256-request temporary fallback until the worker protocol has explicit media replacement, cancellation, malformed-output, and restart tests. PTS/frame metadata is especially important if the worker changes seek strategy.

**Status:** Not fixed

**Review comment:** `FfmpegFrameWorker` still starts a new FFmpeg process for each extracted frame. The implementation has reduced the fallback request count and added bounded cancellation, but it does not provide the persistent, long-lived worker described in the design. The 64-request cap makes this implementation safer; the persistent-worker protocol remains follow-on structural work.

### 3. Cancellation does not terminate FFmpeg processes

**Severity:** High

- `src/ScriptSyncPilot.FunscriptEditor/FfmpegFrameWorker.cs:43-53`
- `src/ScriptSyncPilot.FunscriptEditor/FilmstripFrameRequestScheduler.cs:129-202`
- `src/ScriptSyncPilot.FunscriptEditor/FilmstripFramePipeline.cs:44-51`

Cancellation stops stdout copying/waiting, but `FfmpegFrameWorker` has no kill path. Disposing the `Process` wrapper does not terminate FFmpeg. Stderr is redirected and is never drained, which can also block a process that emits enough diagnostics.

The scheduler releases the callback/semaphore slot when cancellation interrupts `ExtractAsync()`, while the child FFmpeg process may continue running. Rapid zooming can therefore create and leave behind substantially more processes than `maxConcurrency = 2` suggests.

**Fix direction:** Catch cancellation, call `Kill(true)` for the process tree, drain stdout/stderr concurrently, and wait for exit in a bounded cleanup path.

#### Proposed solution

Link each FFmpeg process to the request cancellation token. Start concurrent stdout and stderr reads, and on cancellation call `Kill(entireProcessTree: true)` when the process is still running. Await process exit and both stream tasks with a hard cleanup timeout; if cleanup times out, retain only a diagnostic failure and release the request slot without an unbounded wait. Dispose the process after the bounded cleanup path. Treat cancellation as normal control flow and report only non-cancellation exit failures to the frame pipeline. Add a deliberately slow-decoder test that verifies the child process is terminated.

**Comment:** `Kill(entireProcessTree: true)` is the correct Windows behavior, but cleanup needs a hard timeout rather than unbounded awaits. Process and stream tasks should always be drained before disposal; on timeout, avoid waiting indefinitely or leaking the process wrapper. This fix should be tested with a deliberately slow decoder.

**Status:** Fixed

**Review comment:** Cancellation now starts concurrent stdout/stderr reads, kills the process tree, waits for exit and stream cleanup with a 2-second timeout, and treats cancellation as normal control flow. The direct process lifecycle is substantially safer. A real slow-decoder test would still strengthen verification, but the code addresses the reported leak path.

### 4. Cache memory is bounded only by frame count

**Severity:** High

- `src/ScriptSyncPilot.FunscriptEditor/FfmpegFrameWorker.cs:35-53`
- `src/ScriptSyncPilot.FunscriptEditor/FilmstripFrameCache.cs:43-100`
- `src/ScriptSyncPilot.FunscriptEditor/FilmstripFramePipeline.cs:12-16`

FFmpeg extracts the source frame at original resolution and the cache stores up to 256 full-resolution `Bitmap` instances. Cache capacity is a frame count, not a byte limit. A 256-frame cache can consume several gigabytes for high-resolution/10-bit source media and temporary decoded/output memory.

This can trigger memory pressure during startup or after zooming and may cause the process to stall or be paged heavily.

**Fix direction:** Add FFmpeg scaling/cropping to the fixed 130×73 presentation size, keep full source frames out of cache unless explicitly required, and enforce cache limits by both entry count and byte budget.

#### Proposed solution

Apply the selected SBS crop and scale in FFmpeg’s filter/output command before BMP decoding, targeting 130×73 and a declared 32bpp pixel format. Store only those presentation-sized bitmaps in the cache. Extend cache entries with an estimated byte size, enforce both a maximum entry count and a byte budget, and evict least-recently-used entries until both limits are satisfied. Add a test proving byte-budget eviction occurs before the entry-count limit is reached.

**Comment:** Scaling and crop behavior must be part of the FFmpeg command before BMP decoding, not applied after decoding, or memory pressure is only shifted rather than removed. A byte budget also needs a minimum/maximum policy for `Bitmap.PixelFormat` and a test that verifies eviction occurs before 256 full-resolution entries can accumulate.

**Status:** Fixed

**Review comment:** The FFmpeg command now applies presentation/SBS scaling before decoding BMP output, verifies the 130x73 output size, and the cache has both a 256-entry limit and a 16MB byte budget. Cache tests cover byte-budget eviction. The cache estimate uses 32bpp, which matches the explicit `bgra` output and is consistent with the presentation contract.

### 5. Cache access is not thread-safe

**Severity:** Medium

- `src/ScriptSyncPilot.FunscriptEditor/FilmstripFrameCache.cs:43-100`
- `src/ScriptSyncPilot.FunscriptEditor/FilmstripFramePipeline.cs:32-51`

The scheduler executes callbacks concurrently (`maxConcurrency = 2`). Pipeline callbacks call `TryGet()` and `Put()` concurrently. `TryGet()` mutates `Dictionary` and `LinkedList`; `Put()` mutates them and disposes evicted bitmaps.

No lock or synchronization protects those structures. Intermittent races can corrupt cache state or throw collection/disposal exceptions during extraction and zoom.

**Fix direction:** Protect all cache lookup/move/insert/eviction/disposal operations with one lock, or change the pipeline so only one callback owns cache mutation.

#### Proposed solution

Make the cache internally synchronized with one private lock covering dictionary access, LRU movement, replacement, eviction, and disposal. Never invoke UI callbacks while holding that lock. Expose a short-lived cache lease or immutable render snapshot rather than an untracked borrowed bitmap; the lease/snapshot keeps the frame alive until painting completes, while cache eviction disposes only after no lease remains. Add concurrent get/put/eviction tests.

**Comment:** A lock is safer than changing the scheduler to concurrency 1, because 1 would reduce throughput without fixing cache ownership. Borrowed frames cannot be disposed while an image is being painted, so `TryGet` should either copy the frame reference or expose a cache lease. If copied disposal is required, the cache and control need a clear single-owner lease protocol.

**Status:** Fixed

**Review comment:** `FilmstripFrameCache` now synchronizes dictionary/LRU/disposal operations and exposes `TryAcquire` plus `FilmstripFrameLease` ownership. Eviction is deferred while a lease remains active, and the control stores/releases leases instead of an unowned frame dictionary. Current tests cover cache lease behavior and control lease disposal.

### 6. Media replacement does not cancel or invalidate the active batch

**Severity:** Medium

- `src/ScriptSyncPilot.FunscriptEditor/MainForm.cs:923-930`
- `src/ScriptSyncPilot.FunscriptEditor/FilmstripFramePipeline.cs:32-51`
- `src/ScriptSyncPilot.FunscriptEditor/FilmstripControl.cs:94-111`

Opening a new video increments `_filmstripMediaGeneration` and clears control state, but does not cancel the scheduler batch or invalidate existing FFmpeg processes. Completed old-video frames can pass the `scheduler.IsCurrent()` check because cancellation is only range/batch cancellation, and `FilmstripControl.SetFrame()` publishes by timestamp without verifying the frame source against the current media.

**Fix direction:** Add an explicit pipeline cancel/reset API invoked on OpenVideo, detach/session replacement, thumbnail disable, and close. Reject publication unless `frame.Source.MediaPath/Generation` matches current state and source identity.

#### Proposed solution

Add an idempotent `ResetSource(FilmstripSourceIdentity?)` to the pipeline. It cancels the active scheduler batch, increments the pipeline generation, clears the cache and control frame view, and records the new source identity. Before caching or publishing any result, require both the request source and range generation to match the current pipeline state. Repeat the source check at the UI/control publication boundary, so a late callback cannot repaint after reset. Invoke reset on video replacement, detach/session replacement, disable, and form close.

**Comment:** The reset API should be idempotent and should own `_cache.Clear()` plus source invalidation in one UI-independent operation. Frame cancellation can remain asynchronous, but publication must check the source identity at the UI/control boundary as well as in the pipeline so neither old worker results nor stale callbacks can repaint.

**Status:** Fixed

**Review comment:** `ResetSource()` now cancels the active batch, advances source state, resets the control, and clears the cache. The pipeline and control both verify that request/frame source identity matches the current source before caching or publishing. `InvalidateFilmstrip()` also calls reset from media, setting, detach, close, and FFmpeg-state paths.

### 7. The control retains live-frame references independently of the bounded cache

**Severity:** Medium

- `src/ScriptSyncPilot.FunscriptEditor/FilmstripControl.cs:27-28`
- `src/ScriptSyncPilot.FunscriptEditor/FilmstripControl.cs:94-111`
- `src/ScriptSyncPilot.FunscriptEditor/FilmstripFrameCache.cs:71-100`

The control `_frames` dictionary holds every `SetFrame()` reference until `ClearFrameStates()` or disposal. Cache eviction disposes a frame bitmap, but the control dictionary is not notified and can retain unbounded wrapper entries for prior zoom/scroll positions.

The retained objects no longer hold usable bitmaps after eviction, but the dictionary and frame wrappers grow independently of cache capacity.

**Fix direction:** Make cache publication ownership explicit. Publish a view or remove frames from the control when evicted, and keep `_frames` bounded by the same viewport/cache policy rather than one entry per ever-published timestamp.

#### Proposed solution

Do not retain `FilmstripFrame` objects in the control. Build a bounded viewport snapshot containing timestamp, source identity, and cache leases; replace it on viewport/source changes and release the old leases after the paint cycle. Cap it to visible tiles plus the bounded prefetch margin, and reject snapshots whose source or cache generation no longer matches. This avoids cache lookup on every paint while preventing independently owned bitmap references.

**Comment:** Cache lookup in `OnPaint` can add locking to every paint, so a viewport snapshot is likely simpler. It must not own/dispose cache bitmaps independently, and it must reject a snapshot after media or cache eviction. The control should retain only presentation metadata and request cache-owned frames for visible drawing.

**Status:** Fixed

**Review comment:** The control no longer retains raw `FilmstripFrame` objects. It retains bounded cache leases keyed by timestamp, publishes and clears them with source checks, and limits both state and lease dictionaries with queue eviction. Lease disposal is routed through the cache/control lifecycle.

### 8. Thumbnail disable/unavailable and detach do not invalidate active work

**Severity:** Medium

- `src/ScriptSyncPilot.FunscriptEditor/MainForm.cs:335-343`
- `src/ScriptSyncPilot.FunscriptEditor/MainForm.cs:252-275`

Changing the setting or FFmpeg availability marks the control unavailable, but active extraction is not cancelled. Detach and session replacement similarly do not explicitly cancel the filmstrip extraction batch. The request guard prevents new work, but it does not invalidate already-running work.

**Fix direction:** Centralize filmstrip invalidation/cancel/reset on setting changes, media changes, detach, close, and FFmpeg failure.

#### Proposed solution

Add one idempotent `InvalidateFilmstrip(reason)` lifecycle method in `MainForm`, with separate operations for pipeline cancel/reset, control clearing, and status presentation. It must not touch mpv state or the timeline viewport. Call it from the thumbnail setting handler, FFmpeg discovery/failure path, `OpenVideo`, detach/session replacement, and `FormClosing`; repeated calls during close or replacement should be harmless. Re-enable and request the current visible range only after a valid source and FFmpeg worker are available, while retaining pipeline source-generation checks as the final publication guard.

**Comment:** The method should separate `cancel/reset` from `update status`, so media and settings changes do not accidentally reset mpv state or timeline viewport. It also needs to be safe when called more than once during a form-closing or detach/replacement sequence. The method is not a substitute for source-generation checks in the pipeline.

**Status:** Fixed

**Review comment:** `InvalidateFilmstrip()` is centralized and idempotent in the relevant lifecycle paths. It resets only the thumbnail pipeline/control/status, and repeated calls remain harmless. Source-generation checks remain present in the pipeline and control, providing a second stale-publication guard.

## Structural gaps

- The design says “persistent FFmpeg thumbnail worker,” bounded contiguous range decoding, exact PTS/frame metadata, and frame-accurate extraction. The branch currently launches one process per frame and starts random/point extraction, not one bounded contiguous decode.
- The design says cache entries and request state are bounded. The cache is count-bounded but not memory-bounded, while `_frames` and the range request array have no effective integration bounds.
- Range generation is included in requests but media identity/stale-source rejection is incomplete in publication.
- There is no end-to-end integration test for `MainForm -> planner -> pipeline -> worker -> cache -> control -> seek`.

## Verification performed

- `FilmstripControlTests`: 4 passed.
- `FilmstripFrameCacheTests`: 5 passed.
- `FilmstripFrameRequestSchedulerTests`: 8 passed.
- A combined `FullyQualifiedName~Filmstrip` run did not finish within the 120-second observation window and was stopped. Split test classes completed in milliseconds.
- This run confirms the unit-level control/cache/scheduler behavior passes, but does not exercise real FFmpeg processes, large visible ranges, concurrent cache pressure, or sustained zoom/scroll.

## Recommended priority

1. Add strict request/range limits and debounce/coalescing for zoom/scroll; this directly addresses startup and zoom stalls.
2. Fix process cancellation and process cleanup.
3. Scale FFmpeg output and switch cache limits to memory/byte bounds.
4. Serialize cache operations and invalidate media/session/lifecycle changes explicitly.
5. Replace the frame-at-a-time process implementation with the bounded persistent worker only after the basic stall is contained.
