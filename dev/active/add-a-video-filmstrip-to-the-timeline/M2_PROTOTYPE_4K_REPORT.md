# Filmstrip Extraction Baseline and Range Prototype

- **Date (UTC):** 2026-12-04T10:31:13.0249749+00:00
- **OS:** Microsoft Windows 10.0.26300
- **Runtime:** .NET 10.0.15; X64; 20 logical processors
- **FFmpeg:** ffmpeg version 2026-09-17-git-7070fe638e-full_build-www.gyan.dev Copyright (c) 2000-2026 the FFmpeg developers
- **Media:** .mp4, 22.4 MiB, 15.042 s, h264, 3840x1080, 24 fps
- **Configuration:** 5 cold runs per span; cache capacity 256; max concurrency 2; FFmpeg PTS capture enabled

Media path and file name are intentionally omitted. First-frame timing ends when the decoded frame is cached; WinForms paint/display time is not measured.

## 0.5-second viewport

- **Requested frames per range:** 10
- **Cold runs:** 5; frames ready: 50/50; FFmpeg process starts: 50; max concurrent processes: 2
- **Cold time to first frame-ready thumbnail:** p50 169.7 ms; p95 199.3 ms; n=5
- **Cold time to complete range:** p50 886.1 ms; p95 939.0 ms; n=5
- **Queue wait per request:** p50 345.7 ms; p95 710.2 ms; n=50
- **FFmpeg process-start call:** p50 2.1 ms; p95 5.1 ms; n=50
- **FFmpeg process run:** p50 174.5 ms; p95 181.4 ms; n=50
- **Bitmap decode/copy:** p50 0.2 ms; p95 0.4 ms; n=50
- **Decoded PTS error:** p50 20.0 ms; p95 38.3 ms; n=50
- **FFmpeg image output:** p50 37.1 KiB; p95 37.1 KiB; n=50
- **PTS samples unavailable:** 0
- **Cold failures / stale discards:** 0 / 0
- **Warm cache:** 0.4 ms total; 10/10 cache hits; 0 FFmpeg process starts

## One-process visible-range prototype — 0.5-second viewport

This benchmark-only prototype decodes all requested samples from one bounded FFmpeg range process; it does not alter the editor implementation.
- **Runs:** 5; frames per run: 10; requested/decoded frames: 50/50; FFmpeg process starts: 5
- **Baseline cold range completion:** p50 886.1 ms; p95 939.0 ms; n=5
- **Prototype time to first frame-ready thumbnail:** p50 137.9 ms; p95 141.4 ms; n=5
- **Prototype range completion:** p50 186.4 ms; p95 197.1 ms; n=5
- **Prototype decoded PTS error:** p50 20.0 ms; p95 38.3 ms; n=50
- **Prototype failures:** 0

## 1.0-second viewport

- **Requested frames per range:** 9
- **Cold runs:** 5; frames ready: 45/45; FFmpeg process starts: 45; max concurrent processes: 2
- **Cold time to first frame-ready thumbnail:** p50 162.3 ms; p95 163.1 ms; n=5
- **Cold time to complete range:** p50 865.7 ms; p95 868.5 ms; n=5
- **Queue wait per request:** p50 329.2 ms; p95 697.0 ms; n=45
- **FFmpeg process-start call:** p50 1.9 ms; p95 3.7 ms; n=45
- **FFmpeg process run:** p50 167.6 ms; p95 183.2 ms; n=45
- **Bitmap decode/copy:** p50 0.2 ms; p95 0.3 ms; n=45
- **Decoded PTS error:** p50 21.7 ms; p95 38.3 ms; n=45
- **FFmpeg image output:** p50 37.1 KiB; p95 37.1 KiB; n=45
- **PTS samples unavailable:** 0
- **Cold failures / stale discards:** 0 / 0
- **Warm cache:** 0.0 ms total; 9/9 cache hits; 0 FFmpeg process starts

## One-process visible-range prototype — 1.0-second viewport

This benchmark-only prototype decodes all requested samples from one bounded FFmpeg range process; it does not alter the editor implementation.
- **Runs:** 5; frames per run: 9; requested/decoded frames: 45/45; FFmpeg process starts: 5
- **Baseline cold range completion:** p50 865.7 ms; p95 868.5 ms; n=5
- **Prototype time to first frame-ready thumbnail:** p50 138.0 ms; p95 139.6 ms; n=5
- **Prototype range completion:** p50 192.3 ms; p95 195.0 ms; n=5
- **Prototype decoded PTS error:** p50 21.7 ms; p95 38.3 ms; n=45
- **Prototype failures:** 0

## Rapid range-change scenario

Three ranges were scheduled with 75 ms between them (0.5 s, 1 s, 0.5 s). Superseded batches: 2; cancelled requests: 4; process starts: 13; max concurrent processes: 2; stale frames discarded: 0.
Final range: 9/9 frames ready in 873.9 ms; 0 failures.

