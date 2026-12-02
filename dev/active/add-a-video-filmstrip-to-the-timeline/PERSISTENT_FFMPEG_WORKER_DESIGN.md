# Persistent FFmpeg Worker Design

**Finding:** 2 — FFmpeg is launched once per frame

## Goal

Replace process-per-frame thumbnail extraction with one bounded persistent FFmpeg process per media source.

## Implementation review comments

The goal is achievable, but the protocol below cannot be sent directly to the
stock `ffmpeg.exe`: FFmpeg does not consume newline-delimited JSON commands on
stdin or emit JSON response headers on stdout. The design therefore needs an
explicit worker-host boundary. The recommended implementation is a persistent
application-owned worker (a task/channel or dedicated helper process) that owns
the protocol and owns an FFmpeg child process. The worker host must either:

1. keep one FFmpeg decode stream open and satisfy requests from that stream, or
2. start one bounded contiguous-range FFmpeg decode for each active range while
   keeping only one range decode active for the media source.

Option 2 is a practical first implementation, but it is not literally “one
FFmpeg process for the lifetime of the media source”; the acceptance wording
and verification documents should call it a persistent worker host with one
active FFmpeg range process. If lifetime-persistent FFmpeg is mandatory, the
worker must define how seeks/requests are communicated to FFmpeg itself before
implementation starts.

Additional requirements:

- Define byte order and the exact length-prefix width before writing the parser.
- Define whether `payloadLength` covers only BMP bytes and set a hard maximum
  payload size before allocation.
- Include a worker-generation identifier separate from media and range
  generations so a restarted worker cannot publish an old reply.
- Define request ordering and whether responses may be out of order.
- Keep the media path out of diagnostics and failure messages to avoid leaking
  sensitive local paths.
- Prefer a versioned protocol envelope so future worker changes can be rejected
  cleanly rather than misparsed.

## Responsibilities

### Pipeline

`FilmstripFramePipeline` owns the worker lifecycle and request generation. It must start or replace the worker when media, FFmpeg executable, or presentation mode changes.

### Worker

`FfmpegFrameWorker` owns the FFmpeg process, stdin/stdout protocol, stderr draining, cancellation, and process-tree shutdown.

### Scheduler

`FilmstripFrameRequestScheduler` remains responsible for active-range cancellation, duplicate coalescing, and bounded concurrency.

### Cache

`FilmstripFrameCache` remains responsible for presentation-sized frame ownership, byte limits, LRU eviction, leases, and disposal.

## Protocol

Use newline-delimited JSON commands on stdin and a length-prefixed binary response stream on stdout:

```text
Command:
{
  "requestId": 123,
  "timestampSeconds": 12.345,
  "sourceGeneration": 7,
  "presentationMode": "NoSbs"
}

Response header:
{
  "requestId": 123,
  "status": "frame",
  "timestampSeconds": 12.345,
  "frameIndex": 456,
  "width": 130,
  "height": 73,
  "payloadLength": 37960
}
```

The response header is followed by exactly `payloadLength` BMP bytes. Failure responses contain `status`, `errorCode`, and a non-sensitive diagnostic message. Protocol requests and responses must carry media and range generations.

## Extraction

The worker uses one FFmpeg process for the current media source. It should:

- Apply the selected 16:9/SBS crop and scale to 130x73 before BMP encoding.
- Output BGRA/BMP-compatible presentation frames.
- Verify dimensions and payload length before decoding.
- Preserve exact PTS or frame index in the response when exposed reliably.
- Never use the requested timestamp as exact frame identity unless FFmpeg confirms it.

Initially, retain random seek behavior only if exact PTS/frame identity is verified. If a robust contiguous decode stream is feasible, add it later and keep exact decoded PTS/frame metadata.

## Cancellation

- Queue work in a bounded channel with a strict maximum depth.
- Cancel stale range requests in the pipeline/scheduler.
- Include a generation and request ID in every response.
- Ignore late responses whose generation, source, request ID, or presentation mode is obsolete.
- Kill the process tree for worker reset, cancellation, and close.
- Drain stdout, stderr, and process exit concurrently with a bounded cleanup timeout.

## Lifecycle

`ResetSource()` must cancel and stop the current worker, invalidate all generations, clear control leases, and clear the cache. The worker may be restarted only after the source, FFmpeg executable, and presentation mode are valid again.

The UI must reject worker replies through both pipeline source checks and control source checks.

## Failure contract

- FFmpeg unavailable: disabled/non-blocking filmstrip status.
- Process start failure: worker unavailable; normal timeline and mpv remain usable.
- Malformed frame/error: mark only the affected request failed.
- Protocol restart: restart once for the same source with a new worker generation.
- Persistent restart failure: disable extraction and surface a diagnostic.
- Cancellation: no error/status update and no stale frame publication.
