# Filmstrip Extraction Performance Plan

- **Finding:** 2 — FFmpeg is launched once per frame
- **Status:** M1 and M2 prototype validation complete; range batching selected for M3 editor integration
- **Branch:** `issue/#78-filmstrip-performance`

## Goal

Make visible filmstrip thumbnails load faster while keeping extraction stable, bounded, cancellable, and correctly associated with media timestamps. Choose the simplest extraction strategy that meets measured performance and accuracy requirements.

The number and lifetime of FFmpeg processes are implementation details, not acceptance criteria. This plan and [the design](PERSISTENT_FFMPEG_WORKER_DESIGN.md) are measurement-first and do not mandate process persistence.

## Current baseline

- Each thumbnail request starts a separate FFmpeg process and asks it for one frame.
- The scheduler limits extraction concurrency to two and cancels superseded batches.
- Viewport requests are debounced and capped at 64 requests.
- Extracted frames use the bounded cache and lease ownership already in place.
- The worker tags an image with its requested timestamp; it does not currently report or verify the decoded frame's actual PTS.
- The reported end-to-end time to load the visible images after zoom is about 3–5 seconds.

## Milestone 1 — Measure the existing behavior

- [x] Add opt-in timing for queue wait, FFmpeg startup/extraction, time to first frame-ready thumbnail, and time to complete the requested range.
- [x] Create a repeatable benchmark that runs the current implementation on a fixed set of timestamps and representative media.
- [x] Cover both 0.5-second and 1-second timeline spans, cold and warm cache, and repeated zoom/range changes.
- [x] Record elapsed times, request/frame counts, process starts and maximum concurrent processes. Record media/FFmpeg characteristics without logging private paths.
- [x] Record timestamp error against decoded PTS where available.
- [x] Save the baseline results and environment details in `VERIFICATION.md`.
- [x] Set a measurable latency target from the baseline before choosing an implementation.

The opt-in harness is `src/tools/ScriptSyncPilot.FilmstripBenchmark`; run it from the repository root with `dotnet run --project src\tools\ScriptSyncPilot.FilmstripBenchmark\ScriptSyncPilot.FilmstripBenchmark.csproj -- --media <representative-media> --ffmpeg <ffmpeg-path> --runs 5 --output dev\active\add-a-video-filmstrip-to-the-timeline\M1_BASELINE_REPORT.md`, then summarize the results in `VERIFICATION.md`. It covers fixed 0.5-second and 1-second ranges, cold and warm cache, rapid range changes, process/concurrency counts, stage timings, image output size, and decoded-PTS error when FFmpeg reports it. The report intentionally omits the media path and file name. First-frame timing ends when a frame is cached; WinForms paint/display time is not measured. Performance measurements are opt-in integration benchmarks, not timing assertions in the ordinary unit-test suite.

## Milestone 2 — Select the simplest strategy

- [x] Compare the measured baseline with a prototype that extracts multiple requested frames from one bounded visible-range decode. The benchmark now runs `RangeExtractionPrototype` for the same 0.5-second and 1-second request sets as the baseline.
- [x] Confirm the prototype emits multiple thumbnails per FFmpeg launch; the benchmark reports one process start and all requested frames decoded per range.
- [x] Verify every output thumbnail has a corresponding source PTS in output order and compare it with its requested timestamp; the reference runs report no missing PTS and p95 error below one 24 fps frame.
- [x] Confirm the prototype materially improves measured range completion and meets the M1 latency targets: p95 improved from 939.0 to 197.1 ms (4K, 0.5 s), 868.5 to 195.0 ms (4K, 1 s), 428.9 to 91.7 ms (720p, 0.5 s), and 430.3 to 127.4 ms (720p, 1 s).
- [x] Inspect representative output visually in the editor and verify it does not return stale or misplaced frames.
- [x] Add deterministic tests for cancellation cleanup, malformed/truncated and short output handling, and repeat-run frame/PTS ordering.
- [x] Do not add a custom JSON/binary worker protocol; measurements support in-process range batching and do not show a need for a separate helper process.
- [x] Select range batching for M3 implementation based on its measured target performance; a persistent-worker rewrite is not needed.

The measured prototype is one bounded FFmpeg process per visible range. It is range batching, not a persistent FFmpeg worker, and remains benchmark-only until M3 editor integration.

## Milestone 3 — Implement the selected approach

- [x] Keep request planning, cache lookup, UI publication, and source lifecycle responsibilities separate: planning remains in the request planner, storage in `FilmstripFrameCache`, UI publication in `FilmstripControl`, and active-source tracking in `FilmstripSourceLifecycle`.
- [x] Keep request queues and active extraction bounded; coalesce duplicate samples and cancel work made obsolete by a newer viewport.
- [x] Reject results from obsolete source/range generations and prevent late results from reaching the control.
- [x] Return verified decoded PTS/frame identity with each image. Do not treat the requested seek timestamp as the exact displayed frame time.
- [x] Retain presentation-size limits, cache byte/entry limits, and lease-safe disposal.
- [x] Keep extraction failures and cancellation non-blocking for timeline editing and playback.
- [x] Preserve the current implementation as the comparison baseline until the selected approach passes verification.

## Milestone 4 — Correctness and stability tests

- [x] Test timestamp/PTS association, frame ordering, dimensions, and malformed output handling.
- [x] Test cancellation during extraction, rapid viewport replacement, source reset, and disposal.
- [x] Test that stale results cannot publish after a newer range or media source is active.
- [x] Test bounded queues/concurrency and cache/lease behavior under eviction.
- [x] Keep unit tests deterministic; test behavior, not machine-dependent elapsed-time thresholds.

## Milestone 5 — Compare with baseline

- [x] Run baseline and candidate using the same machine, FFmpeg build, media, timestamps, cache state, and viewport spans.
- [x] Compare time to first thumbnail and time to complete the visible range, including median and p95 across repeated runs.
- [x] Compare verified PTS error, missed/failed frames, process starts, peak concurrency, memory, and cancellation behavior.
- [x] Accept the candidate benchmark only after it meets the latency target set in Milestone 1 and does not regress accuracy, stability, or resource bounds.
- [x] Record the results, environment, known limitations, and chosen strategy in `VERIFICATION.md`.
- [ ] Remove the baseline/fallback path only after the candidate is integrated into the editor and passes the comparison, correctness, and manual checks. The benchmark-only range prototype is not sufficient evidence for removal.

## Acceptance criteria

- On the measured 3840x1080, 24 fps reference clip, p95 time to first frame-ready thumbnail is at most 500 ms, p95 range completion is at most 1,000 ms for the 0.5-second span and 800 ms for the 1-second span; on the 1280x720 reference clip, p95 range completion does not exceed 450 ms.
- Visible thumbnails load materially faster than the reported 3–5 second baseline while meeting the reference-media targets.
- Every displayed thumbnail has verified media-time identity within one video frame of its selected/requested sample.
- Superseded or cancelled work never publishes stale frames.
- Queue depth, active extraction, cache memory, and frame ownership remain bounded.
- Extraction failures do not block timeline editing or playback.
- The selected approach is no more complex than needed to meet these criteria.
