# Persistent FFmpeg Worker Implementation Plan

**Finding:** 2 — FFmpeg is launched once per frame

**Status:** Proposed

**Related design:** [PERSISTENT_FFMPEG_WORKER_DESIGN.md](PERSISTENT_FFMPEG_WORKER_DESIGN.md)

## Implementation review comments

This plan is achievable, but Milestone 1 must first resolve the protocol
boundary. The application cannot write the JSON command format directly to
stock FFmpeg stdin. Add a worker host abstraction and choose explicitly between
an always-open decode stream and a persistent worker host that owns one bounded
FFmpeg range process at a time. Do not mark the acceptance criterion “one active
extraction worker” as equivalent to “one FFmpeg process for the whole media
source” unless the selected protocol genuinely provides that behavior.

Before implementation, add these decisions to Milestone 1:

- Protocol version, newline encoding, length-prefix width and byte order.
- Maximum command size and maximum payload size.
- Worker-generation field and restart semantics.
- Ordered versus out-of-order responses.
- A non-sensitive diagnostic/error-code contract.
- Whether the first implementation uses an always-open stream or bounded
  contiguous range decoding.

The existing `FfmpegFrameWorker` should not be incrementally adapted in a way
that leaves process-per-frame calls behind a persistent-looking API. Keep the
fallback explicit until the worker-host acceptance tests pass, then remove it.

## Milestone 1 — Protocol and worker abstraction

- [ ] Define a stable command/result message model and binary frame framing.
- [ ] Resolve the worker-host/stock-FFmpeg protocol boundary and document the selected decode strategy.
- [ ] Define protocol version, framing byte order, command/payload limits, worker generation, response ordering, and non-sensitive diagnostics.
- [ ] Add request ID, media source, media generation, range generation, and presentation mode to worker requests.
- [ ] Add exact PTS/frame-index metadata and strict dimension/payload validation.
- [ ] Replace direct `ExtractAsync(mediaPath, request, token)` behavior with worker start/request/result/stop operations.
- [ ] Add structured malformed-response, restart, and process-start failure handling.

## Milestone 2 — Persistent process lifecycle

- [ ] Start one worker process per media source.
- [ ] Restart on media, FFmpeg executable, or presentation-mode changes.
- [ ] Use one bounded request channel and one process-response reader.
- [ ] Drain stderr continuously and route diagnostics through existing logging/status behavior.
- [ ] Cancel/reset active work through `FilmstripFramePipeline.ResetSource()`.
- [ ] Kill the process tree and complete bounded stream/process cleanup on reset and close.

## Milestone 3 — Pipeline integration

- [ ] Keep range scheduling and duplicate coalescing in `FilmstripFrameRequestScheduler`.
- [ ] Ensure cache lookup and frame publication use the existing leases and 16MB/256-entry limits.
- [ ] Reject results unless source, media generation, range generation, request ID, and presentation mode remain current.
- [ ] Prevent stale worker replies from reaching `FilmstripControl`.
- [ ] Preserve paused/playing mpv behavior; this worker change does not alter exact seek handling.

## Milestone 4 — Tests

- [ ] Add unit tests for command/result serialization and malformed frame payloads.
- [ ] Add tests for exact PTS/frame-index validation.
- [ ] Add tests for stale source, stale range, stale request ID, and presentation-mode replies.
- [ ] Add tests for worker restart and process replacement.
- [ ] Add tests for cancellation and process-tree cleanup using slow or blocked FFmpeg fixtures.
- [ ] Add cache/control tests for worker results that arrive after eviction or source reset.
- [ ] Add a bounded queue test that verifies no unbounded backlog can accumulate during rapid zoom/scroll.

## Milestone 5 — Verification

- [ ] Run the Release build and complete solution test suite.
- [ ] Run focused filmstrip tests in both fixed and rapid zoom/scroll conditions.
- [ ] Verify startup, long media, 4K media, media replacement, detach, close, and FFmpeg failure.
- [ ] Measure startup delay, frame latency, active process count, peak memory, and cache eviction.
- [ ] Record FFmpeg version, container/media details, extraction settings, and known limitations in `VERIFICATION.md`.
- [ ] Remove the process-per-frame fallback only after persistent-worker checks pass.

## Acceptance criteria

- A media source has at most one active extraction worker.
- The request queue is bounded and rapid viewport changes cannot enqueue unbounded work.
- Cancelled, reset, or replaced media never publish stale frames.
- Frame output is presentation-sized and carries exact verified media identity.
- Worker/cancellation failure does not block timeline editing or mpv control.
- Cache and control ownership remain valid during worker response, eviction, and disposal.
- Existing unit/build/suite tests pass before the fallback is removed.
