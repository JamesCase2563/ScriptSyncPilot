# Filmstrip Extraction Baseline and Range Prototype

- **Date (UTC):** 2026-12-04T10:31:25.0200568+00:00
- **OS:** Microsoft Windows 10.0.26300
- **Runtime:** .NET 10.0.15; X64; 20 logical processors
- **FFmpeg:** ffmpeg version 2026-09-17-git-7070fe638e-full_build-www.gyan.dev Copyright (c) 2000-2026 the FFmpeg developers
- **Media:** .mp4, 8.7 MiB, 25.167 s, h264, 1280x720, 24 fps
- **Configuration:** 5 cold runs per span; cache capacity 256; max concurrency 2; FFmpeg PTS capture enabled

Media path and file name are intentionally omitted. First-frame timing ends when the decoded frame is cached; WinForms paint/display time is not measured.

## 0.5-second viewport

- **Requested frames per range:** 10
- **Cold runs:** 5; frames ready: 50/50; FFmpeg process starts: 50; max concurrent processes: 2
- **Cold time to first frame-ready thumbnail:** p50 78.4 ms; p95 96.0 ms; n=5
- **Cold time to complete range:** p50 399.7 ms; p95 428.9 ms; n=5
- **Queue wait per request:** p50 159.5 ms; p95 322.6 ms; n=50
- **FFmpeg process-start call:** p50 1.9 ms; p95 5.4 ms; n=50
- **FFmpeg process run:** p50 77.4 ms; p95 80.7 ms; n=50
- **Bitmap decode/copy:** p50 0.2 ms; p95 0.5 ms; n=50
- **Decoded PTS error:** p50 15.0 ms; p95 38.3 ms; n=50
- **FFmpeg image output:** p50 37.1 KiB; p95 37.1 KiB; n=50
- **PTS samples unavailable:** 0
- **Cold failures / stale discards:** 0 / 0
- **Warm cache:** 0.4 ms total; 10/10 cache hits; 0 FFmpeg process starts

## One-process visible-range prototype — 0.5-second viewport

This benchmark-only prototype decodes all requested samples from one bounded FFmpeg range process; it does not alter the editor implementation.
- **Runs:** 5; frames per run: 10; requested/decoded frames: 50/50; FFmpeg process starts: 5
- **Baseline cold range completion:** p50 399.7 ms; p95 428.9 ms; n=5
- **Prototype time to first frame-ready thumbnail:** p50 64.0 ms; p95 65.1 ms; n=5
- **Prototype range completion:** p50 83.1 ms; p95 91.7 ms; n=5
- **Prototype decoded PTS error:** p50 15.0 ms; p95 38.3 ms; n=50
- **Prototype failures:** 0

## 1.0-second viewport

- **Requested frames per range:** 10
- **Cold runs:** 5; frames ready: 50/50; FFmpeg process starts: 50; max concurrent processes: 2
- **Cold time to first frame-ready thumbnail:** p50 74.6 ms; p95 79.9 ms; n=5
- **Cold time to complete range:** p50 424.5 ms; p95 430.3 ms; n=5
- **Queue wait per request:** p50 161.5 ms; p95 345.7 ms; n=50
- **FFmpeg process-start call:** p50 1.9 ms; p95 3.5 ms; n=50
- **FFmpeg process run:** p50 76.5 ms; p95 112.8 ms; n=50
- **Bitmap decode/copy:** p50 0.2 ms; p95 0.3 ms; n=50
- **Decoded PTS error:** p50 20.0 ms; p95 40.0 ms; n=50
- **FFmpeg image output:** p50 37.1 KiB; p95 37.1 KiB; n=50
- **PTS samples unavailable:** 0
- **Cold failures / stale discards:** 0 / 0
- **Warm cache:** 0.0 ms total; 10/10 cache hits; 0 FFmpeg process starts

## One-process visible-range prototype — 1.0-second viewport

This benchmark-only prototype decodes all requested samples from one bounded FFmpeg range process; it does not alter the editor implementation.
- **Runs:** 5; frames per run: 10; requested/decoded frames: 50/50; FFmpeg process starts: 5
- **Baseline cold range completion:** p50 424.5 ms; p95 430.3 ms; n=5
- **Prototype time to first frame-ready thumbnail:** p50 103.4 ms; p95 105.2 ms; n=5
- **Prototype range completion:** p50 124.0 ms; p95 127.4 ms; n=5
- **Prototype decoded PTS error:** p50 20.0 ms; p95 40.0 ms; n=50
- **Prototype failures:** 0

## Rapid range-change scenario

Three ranges were scheduled with 75 ms between them (0.5 s, 1 s, 0.5 s). Superseded batches: 2; cancelled requests: 4; process starts: 17; max concurrent processes: 2; stale frames discarded: 0.
Final range: 9/9 frames ready in 430.4 ms; 0 failures.

