# Filmstrip Extraction Performance Design

- **Finding:** 2 — FFmpeg is launched once per frame
- **Status:** Measurement-first; extraction strategy not selected

The filename is retained for existing links. A persistent FFmpeg process is not a requirement; the design goal is fast, stable, bounded thumbnail extraction with verified media-time identity.

## Current baseline

Each thumbnail request starts a separate FFmpeg process and requests one frame. The scheduler bounds concurrency and cancels superseded batches, while the pipeline uses the bounded frame cache and publishes through leases. The worker currently tags each image with its requested timestamp and does not verify the actual decoded PTS. Visible images have been reported to take about 3–5 seconds to load after zoom.

## Candidate strategies

### Current process-per-thumbnail approach

Keep the existing bounded extraction model and improve it only if baseline measurements identify a specific bottleneck. This remains the simplest option and the performance comparison baseline.

### Bounded visible-range batching

Run one FFmpeg invocation for a short visible range and emit multiple requested thumbnails from that decode. This is the preferred prototype if baseline measurements show repeated process startup or seeking is a significant cost. It must map every emitted image to its verified PTS and request, cancel promptly when the range becomes stale, and avoid decoding or retaining unbounded work.

### Persistent worker host

Consider a long-lived application-owned worker only if measurements show range batching is insufficient or repeated setup remains a significant cost. The host may be an in-process task/channel or a helper process; stock `ffmpeg.exe` does not accept the proposed newline-delimited JSON request protocol directly. Any custom inter-process protocol is conditional on choosing a separate helper process and demonstrating that its complexity is justified.

## Shared responsibilities

### Pipeline

Own media/range generations, cache lookup, worker lifecycle, and publication checks. Reject results that belong to an obsolete source or viewport range.

### Scheduler

Own bounded concurrency, duplicate coalescing, request ordering, and cancellation when a newer viewport supersedes active work.

### Extractor

Own FFmpeg arguments, output parsing, stderr draining, cancellation, and process-tree cleanup. Return each image with verified decoded PTS or frame identity; do not treat a requested seek time as exact frame identity.

### Cache and control

Keep presentation-sized image ownership, byte/entry limits, LRU eviction, leases, and disposal in the existing cache/control path. UI publication must remain non-blocking and reject stale media results.

## Correctness and stability requirements

- Every image is associated with its actual decoded PTS or frame index and is within one video frame of its selected sample.
- Output dimensions and payload sizes are validated before image allocation or publication.
- Queue depth, concurrent extraction, memory, and retained leases remain bounded.
- Cancellation, source reset, rapid zoom/scroll, and close cannot publish stale results or leak processes/resources.
- FFmpeg startup, malformed output, and extraction failures do not block timeline editing or mpv control; diagnostics must not expose private media paths.
- Presentation mode, media identity, and range generation are included in result validation wherever needed to reject stale output.

## Benchmark and decision gate

Measure the current implementation first, then compare any candidate using the same machine, FFmpeg build, media, timestamps, cache state, and viewport spans. Record time to first thumbnail, time to complete the visible range, median and p95 latency, process starts, peak concurrency, memory, missed/failed frames, and PTS error. Use representative cold/warm runs for 0.5-second and 1-second spans.

Do not add a timing assertion to ordinary unit tests. Set the latency target from the baseline, and adopt a candidate only if it materially improves visible load time without regressing timestamp accuracy, stability, cancellation, or resource bounds. Keep the current implementation if it meets the target after focused improvements.

## Conditional protocol requirements

Only if a separate helper process is selected, define protocol versioning, newline encoding, length-prefix width and byte order, maximum command/payload sizes, request IDs, worker generations, response ordering, and non-sensitive error codes before implementation. Prefer an in-process channel when it meets the measured goal; do not add JSON/binary framing solely to make the worker appear persistent.
