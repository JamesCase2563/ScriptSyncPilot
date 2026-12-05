# Filmstrip Extraction Baseline and Range Prototype

- **Date (UTC):** 2026-12-04T08:27:42.5053770+00:00
- **OS:** Microsoft Windows 10.0.26300
- **Runtime:** .NET 10.0.15; X64; 20 logical processors
- **FFmpeg:** ffmpeg version 2026-09-17-git-7070fe638e-full_build-www.gyan.dev Copyright (c) 2000-2026 the FFmpeg developers
- **Media:** .mp4, 22.4 MiB, 15.042 s, h264, 3840x1080, 24 fps
- **Configuration:** 1 cold runs per span; cache capacity 256; max concurrency 2; FFmpeg PTS capture enabled

Media path and file name are intentionally omitted. First-frame timing ends when the decoded frame is cached; WinForms paint/display time is not measured.

## 0.5-second viewport

- **Requested frames per range:** 10
- **Cold runs:** 1; frames ready: 10/10; FFmpeg process starts: 10; max concurrent processes: 2
- **Cold time to first frame-ready thumbnail:** p50 183.7 ms; p95 183.7 ms; n=1
- **Cold time to complete range:** p50 897.2 ms; p95 897.2 ms; n=1
- **Queue wait per request:** p50 356.3 ms; p95 716.4 ms; n=10
- **FFmpeg process-start call:** p50 3.4 ms; p95 6.7 ms; n=10
- **FFmpeg process run:** p50 170.2 ms; p95 182.1 ms; n=10
- **Bitmap decode/copy:** p50 0.3 ms; p95 6.3 ms; n=10
- **Decoded PTS error:** p50 20.0 ms; p95 38.3 ms; n=10
- **FFmpeg image output:** p50 37.1 KiB; p95 37.1 KiB; n=10
- **PTS samples unavailable:** 0
- **Cold failures / stale discards:** 0 / 0
- **Warm cache:** 0.4 ms total; 10/10 cache hits; 0 FFmpeg process starts

## One-process visible-range prototype — 0.5-second viewport

This benchmark-only prototype decodes all requested samples from one bounded FFmpeg range process; it does not alter the editor implementation.
- **Runs:** 1; frames per run: 10; requested/decoded frames: 10/10; FFmpeg process starts: 1
- **Baseline cold range completion:** p50 897.2 ms; p95 897.2 ms; n=1
- **Prototype time to first decoded thumbnail:** p50 140.7 ms; p95 140.7 ms; n=1
- **Prototype range completion:** p50 197.5 ms; p95 197.5 ms; n=1
- **Prototype decoded PTS error:** p50 20.0 ms; p95 38.3 ms; n=10
- **Prototype failures:** 0

## 1.0-second viewport

- **Requested frames per range:** 9
- **Cold runs:** 1; frames ready: 9/9; FFmpeg process starts: 9; max concurrent processes: 2
- **Cold time to first frame-ready thumbnail:** p50 164.0 ms; p95 164.0 ms; n=1
- **Cold time to complete range:** p50 873.7 ms; p95 873.7 ms; n=1
- **Queue wait per request:** p50 335.0 ms; p95 704.6 ms; n=9
- **FFmpeg process-start call:** p50 3.1 ms; p95 4.8 ms; n=9
- **FFmpeg process run:** p50 169.1 ms; p95 182.4 ms; n=9
- **Bitmap decode/copy:** p50 0.2 ms; p95 0.2 ms; n=9
- **Decoded PTS error:** p50 21.7 ms; p95 38.3 ms; n=9
- **FFmpeg image output:** p50 37.1 KiB; p95 37.1 KiB; n=9
- **PTS samples unavailable:** 0
- **Cold failures / stale discards:** 0 / 0
- **Warm cache:** 0.0 ms total; 9/9 cache hits; 0 FFmpeg process starts

## One-process visible-range prototype — 1.0-second viewport

This benchmark-only prototype decodes all requested samples from one bounded FFmpeg range process; it does not alter the editor implementation.
- **Runs:** 1; frames per run: 9; requested/decoded frames: 9/9; FFmpeg process starts: 1
- **Baseline cold range completion:** p50 873.7 ms; p95 873.7 ms; n=1
- **Prototype time to first decoded thumbnail:** p50 134.6 ms; p95 134.6 ms; n=1
- **Prototype range completion:** p50 186.5 ms; p95 186.5 ms; n=1
- **Prototype decoded PTS error:** p50 21.7 ms; p95 38.3 ms; n=9
- **Prototype failures:** 0

## Rapid range-change scenario

Three ranges were scheduled with 75 ms between them (0.5 s, 1 s, 0.5 s). Superseded batches: 2; cancelled requests: 4; process starts: 13; max concurrent processes: 2; stale frames discarded: 0.
Final range: 9/9 frames ready in 887.2 ms; 0 failures.

