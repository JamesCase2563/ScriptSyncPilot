# Filmstrip Extraction Baseline

- **Date (UTC):** 2026-12-04T07:39:02.7361685+00:00
- **OS:** Microsoft Windows 10.0.26300
- **Runtime:** .NET 10.0.15; X64; 20 logical processors
- **FFmpeg:** ffmpeg version 2026-09-17-git-7070fe638e-full_build-www.gyan.dev Copyright (c) 2000-2026 the FFmpeg developers
- **Media:** .mp4, 22.4 MiB, 15.042 s, h264, 3840x1080, 24 fps
- **Configuration:** 1 cold runs per span; cache capacity 256; max concurrency 2; FFmpeg PTS capture enabled

Media path and file name are intentionally omitted. First-frame timing ends when the decoded frame is cached; WinForms paint/display time is not measured.

## 0.5-second viewport

- **Requested frames per range:** 10
- **Cold runs:** 1; frames ready: 10/10; FFmpeg process starts: 10; max concurrent processes: 2
- **Cold time to first frame-ready thumbnail:** p50 194.2 ms; p95 194.2 ms; n=1
- **Cold time to complete range:** p50 893.1 ms; p95 893.1 ms; n=1
- **Queue wait per request:** p50 363.4 ms; p95 722.8 ms; n=10
- **FFmpeg process-start call:** p50 3.2 ms; p95 5.4 ms; n=10
- **FFmpeg process run:** p50 170.7 ms; p95 177.8 ms; n=10
- **Bitmap decode/copy:** p50 0.3 ms; p95 6.3 ms; n=10
- **Decoded PTS error:** p50 20.0 ms; p95 38.3 ms; n=10
- **FFmpeg image output:** p50 37.1 KiB; p95 37.1 KiB; n=10
- **PTS samples unavailable:** 0
- **Cold failures / stale discards:** 0 / 0
- **Warm cache:** 0.6 ms total; 10/10 cache hits; 0 FFmpeg process starts

## 1.0-second viewport

- **Requested frames per range:** 9
- **Cold runs:** 1; frames ready: 9/9; FFmpeg process starts: 9; max concurrent processes: 2
- **Cold time to first frame-ready thumbnail:** p50 158.3 ms; p95 158.3 ms; n=1
- **Cold time to complete range:** p50 849.7 ms; p95 849.7 ms; n=1
- **Queue wait per request:** p50 325.9 ms; p95 686.7 ms; n=9
- **FFmpeg process-start call:** p50 3.0 ms; p95 3.6 ms; n=9
- **FFmpeg process run:** p50 165.1 ms; p95 179.4 ms; n=9
- **Bitmap decode/copy:** p50 0.2 ms; p95 0.3 ms; n=9
- **Decoded PTS error:** p50 21.7 ms; p95 38.3 ms; n=9
- **FFmpeg image output:** p50 37.1 KiB; p95 37.1 KiB; n=9
- **PTS samples unavailable:** 0
- **Cold failures / stale discards:** 0 / 0
- **Warm cache:** 0.0 ms total; 9/9 cache hits; 0 FFmpeg process starts

## Rapid range-change scenario

Three ranges were scheduled with 75 ms between them (0.5 s, 1 s, 0.5 s). Superseded batches: 2; cancelled requests: 4; process starts: 13; max concurrent processes: 2; stale frames discarded: 0.
Final range: 9/9 frames ready in 861.4 ms; 0 failures.

## One-process visible-range prototype

This prototype is benchmark-only. It starts one FFmpeg process per bounded visible range, emits multiple 130×73 BMP frames, validates BMP framing/dimensions, and does not alter the editor implementation.
- **Runs:** 2; requested frames: 19; decoded frames: 19; FFmpeg process starts: 2
- **Prototype time to first decoded thumbnail:** p50 132.1 ms; p95 139.3 ms; n=2
- **Prototype range completion:** p50 181.2 ms; p95 188.7 ms; n=2
- **Prototype decoded PTS error:** p50 0.0 ms; p95 65.0 ms; n=18
- **Prototype failures:** 0

