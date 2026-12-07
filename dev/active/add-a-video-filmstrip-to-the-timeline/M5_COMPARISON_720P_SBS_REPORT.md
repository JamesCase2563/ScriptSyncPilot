# Filmstrip Extraction Baseline and Range Prototype

- **Date (UTC):** 2026-12-06T11:28:16.9681120+00:00
- **OS:** Microsoft Windows 10.0.26300
- **Runtime:** .NET 10.0.15; X64; 20 logical processors
- **FFmpeg:** ffmpeg version 2026-09-17-git-7070fe638e-full_build-www.gyan.dev Copyright (c) 2000-2026 the FFmpeg developers
- **Media:** .avi, 271.3 MiB, 596.458 s, msmpeg4v2, 1280x720, 24 fps
- **Configuration:** 5 cold runs per span; cache capacity 256; max concurrency 2; FFmpeg PTS capture enabled

Media path and file name are intentionally omitted. First-frame timing ends when the decoded frame is cached; WinForms paint/display time is not measured.

## 0.5-second viewport

- **Requested frames per range:** 9
- **Cold runs:** 5; frames ready: 45/45; FFmpeg process starts: 45; max concurrent processes: 2
- **Cold time to first frame-ready thumbnail:** p50 41.8 ms; p95 107.5 ms; n=5
- **Cold time to complete range:** p50 226.7 ms; p95 301.6 ms; n=5
- **Queue wait per request:** p50 88.5 ms; p95 204.0 ms; n=45
- **FFmpeg process-start call:** p50 1.6 ms; p95 4.8 ms; n=45
- **FFmpeg process run:** p50 43.4 ms; p95 49.7 ms; n=45
- **Bitmap decode/copy:** p50 0.2 ms; p95 0.4 ms; n=45
- **Decoded PTS error:** p50 11.7 ms; p95 20.0 ms; n=45
- **FFmpeg image output:** p50 37.1 KiB; p95 37.1 KiB; n=45
- **PTS samples unavailable:** 0
- **Cold failures / stale discards:** 0 / 0
- **Warm cache:** 0.3 ms total; 9/9 cache hits; 0 FFmpeg process starts

## One-process visible-range prototype — 0.5-second viewport

This benchmark-only prototype decodes all requested samples from one bounded FFmpeg range process; it does not alter the editor implementation.
- **Runs:** 5; frames per run: 9; requested/decoded frames: 45/45; FFmpeg process starts: 5
- **Baseline cold range completion:** p50 226.7 ms; p95 301.6 ms; n=5
- **Prototype time to first frame-ready thumbnail:** p50 37.2 ms; p95 41.3 ms; n=5
- **Prototype range completion:** p50 49.2 ms; p95 60.6 ms; n=5
- **Prototype decoded PTS error:** p50 20.0 ms; p95 40.0 ms; n=45
- **Prototype failures:** 0

## 1.0-second viewport

- **Requested frames per range:** 9
- **Cold runs:** 5; frames ready: 45/45; FFmpeg process starts: 45; max concurrent processes: 2
- **Cold time to first frame-ready thumbnail:** p50 118.4 ms; p95 148.0 ms; n=5
- **Cold time to complete range:** p50 307.6 ms; p95 336.1 ms; n=5
- **Queue wait per request:** p50 159.2 ms; p95 255.1 ms; n=45
- **FFmpeg process-start call:** p50 1.5 ms; p95 2.9 ms; n=45
- **FFmpeg process run:** p50 46.0 ms; p95 119.0 ms; n=45
- **Bitmap decode/copy:** p50 0.2 ms; p95 0.3 ms; n=45
- **Decoded PTS error:** p50 10.0 ms; p95 20.0 ms; n=45
- **FFmpeg image output:** p50 37.1 KiB; p95 37.1 KiB; n=45
- **PTS samples unavailable:** 0
- **Cold failures / stale discards:** 0 / 0
- **Warm cache:** 0.0 ms total; 9/9 cache hits; 0 FFmpeg process starts

## One-process visible-range prototype — 1.0-second viewport

This benchmark-only prototype decodes all requested samples from one bounded FFmpeg range process; it does not alter the editor implementation.
- **Runs:** 5; frames per run: 9; requested/decoded frames: 45/45; FFmpeg process starts: 5
- **Baseline cold range completion:** p50 307.6 ms; p95 336.1 ms; n=5
- **Prototype time to first frame-ready thumbnail:** p50 114.1 ms; p95 114.7 ms; n=5
- **Prototype range completion:** p50 134.5 ms; p95 136.2 ms; n=5
- **Prototype decoded PTS error:** p50 20.0 ms; p95 40.0 ms; n=45
- **Prototype failures:** 0

## Rapid range-change scenario

Three ranges were scheduled with 75 ms between them (0.5 s, 1 s, 0.5 s). Superseded batches: 2; cancelled requests: 4; process starts: 18; max concurrent processes: 2; stale frames discarded: 0.
Final range: 10/10 frames ready in 309.0 ms; 0 failures.

