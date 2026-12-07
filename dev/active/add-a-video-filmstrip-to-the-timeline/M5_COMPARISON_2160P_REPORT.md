# Filmstrip Extraction Baseline and Range Prototype

- **Date (UTC):** 2026-12-06T11:28:27.3808517+00:00
- **OS:** Microsoft Windows 10.0.26300
- **Runtime:** .NET 10.0.15; X64; 20 logical processors
- **FFmpeg:** ffmpeg version 2026-09-17-git-7070fe638e-full_build-www.gyan.dev Copyright (c) 2000-2026 the FFmpeg developers
- **Media:** .mp4, 603.7 MiB, 634.6 s, h264, 3840x2160, 30 fps
- **Configuration:** 5 cold runs per span; cache capacity 256; max concurrency 2; FFmpeg PTS capture enabled

Media path and file name are intentionally omitted. First-frame timing ends when the decoded frame is cached; WinForms paint/display time is not measured.

## 0.5-second viewport

- **Requested frames per range:** 10
- **Cold runs:** 5; frames ready: 50/50; FFmpeg process starts: 50; max concurrent processes: 2
- **Cold time to first frame-ready thumbnail:** p50 233.1 ms; p95 317.1 ms; n=5
- **Cold time to complete range:** p50 1235.0 ms; p95 1425.1 ms; n=5
- **Queue wait per request:** p50 474.5 ms; p95 977.9 ms; n=50
- **FFmpeg process-start call:** p50 1.8 ms; p95 3.9 ms; n=50
- **FFmpeg process run:** p50 246.8 ms; p95 286.3 ms; n=50
- **Bitmap decode/copy:** p50 0.2 ms; p95 0.6 ms; n=50
- **Decoded PTS error:** p50 6.7 ms; p95 31.7 ms; n=50
- **FFmpeg image output:** p50 37.1 KiB; p95 37.1 KiB; n=50
- **PTS samples unavailable:** 0
- **Cold failures / stale discards:** 0 / 0
- **Warm cache:** 0.3 ms total; 10/10 cache hits; 0 FFmpeg process starts

## One-process visible-range prototype — 0.5-second viewport

This benchmark-only prototype decodes all requested samples from one bounded FFmpeg range process; it does not alter the editor implementation.
- **Runs:** 5; frames per run: 10; requested/decoded frames: 50/50; FFmpeg process starts: 5
- **Baseline cold range completion:** p50 1235.0 ms; p95 1425.1 ms; n=5
- **Prototype time to first frame-ready thumbnail:** p50 190.5 ms; p95 196.6 ms; n=5
- **Prototype range completion:** p50 274.6 ms; p95 285.8 ms; n=5
- **Prototype decoded PTS error:** p50 6.7 ms; p95 31.7 ms; n=50
- **Prototype failures:** 0

## 1.0-second viewport

- **Requested frames per range:** 10
- **Cold runs:** 5; frames ready: 50/50; FFmpeg process starts: 50; max concurrent processes: 2
- **Cold time to first frame-ready thumbnail:** p50 458.8 ms; p95 514.9 ms; n=5
- **Cold time to complete range:** p50 1458.3 ms; p95 1526.5 ms; n=5
- **Queue wait per request:** p50 690.9 ms; p95 1188.7 ms; n=50
- **FFmpeg process-start call:** p50 1.6 ms; p95 2.9 ms; n=50
- **FFmpeg process run:** p50 256.7 ms; p95 470.4 ms; n=50
- **Bitmap decode/copy:** p50 0.2 ms; p95 0.3 ms; n=50
- **Decoded PTS error:** p50 13.3 ms; p95 30.0 ms; n=50
- **FFmpeg image output:** p50 37.1 KiB; p95 37.1 KiB; n=50
- **PTS samples unavailable:** 0
- **Cold failures / stale discards:** 0 / 0
- **Warm cache:** 0.0 ms total; 10/10 cache hits; 0 FFmpeg process starts

## One-process visible-range prototype — 1.0-second viewport

This benchmark-only prototype decodes all requested samples from one bounded FFmpeg range process; it does not alter the editor implementation.
- **Runs:** 5; frames per run: 10; requested/decoded frames: 50/50; FFmpeg process starts: 5
- **Baseline cold range completion:** p50 1458.3 ms; p95 1526.5 ms; n=5
- **Prototype time to first frame-ready thumbnail:** p50 323.9 ms; p95 330.6 ms; n=5
- **Prototype range completion:** p50 426.5 ms; p95 435.1 ms; n=5
- **Prototype decoded PTS error:** p50 13.3 ms; p95 30.0 ms; n=50
- **Prototype failures:** 0

## Rapid range-change scenario

Three ranges were scheduled with 75 ms between them (0.5 s, 1 s, 0.5 s). Superseded batches: 2; cancelled requests: 4; process starts: 13; max concurrent processes: 2; stale frames discarded: 0.
Final range: 9/9 frames ready in 1473.7 ms; 0 failures.

