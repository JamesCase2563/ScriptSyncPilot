# Filmstrip Extraction Baseline

- **Date (UTC):** 2026-12-03T05:58:20.5113395+00:00
- **OS:** Microsoft Windows 10.0.26300
- **Runtime:** .NET 10.0.15; X64; 20 logical processors
- **FFmpeg:** ffmpeg version 2026-09-17-git-7070fe638e-full_build-www.gyan.dev Copyright (c) 2000-2026 the FFmpeg developers
- **Media:** .mp4, 8.7 MiB, 25.167 s, h264, 1280x720, 24 fps
- **Configuration:** 5 cold runs per span; cache capacity 256; max concurrency 2; FFmpeg PTS capture enabled

Media path and file name are intentionally omitted. First-frame timing ends when the decoded frame is cached; WinForms paint/display time is not measured.

## 0.5-second viewport

- **Requested frames per range:** 10
- **Cold runs:** 5; frames ready: 50/50; FFmpeg process starts: 50; max concurrent processes: 2
- **Cold time to first frame-ready thumbnail:** p50 81.1 ms; p95 91542.8 ms; n=5
- **Cold time to complete range:** p50 414.3 ms; p95 91883.0 ms; n=5
- **Queue wait per request:** p50 163.6 ms; p95 91713.4 ms; n=50
- **FFmpeg process-start call:** p50 2.2 ms; p95 4.8 ms; n=50
- **FFmpeg process run:** p50 80.2 ms; p95 84.5 ms; n=50
- **Bitmap decode/copy:** p50 0.2 ms; p95 0.4 ms; n=50
- **Decoded PTS error:** p50 15.0 ms; p95 38.3 ms; n=50
- **FFmpeg image output:** p50 37.1 KiB; p95 37.1 KiB; n=50
- **PTS samples unavailable:** 0
- **Cold failures / stale discards:** 0 / 0
- **Warm cache:** 0.3 ms total; 10/10 cache hits; 0 FFmpeg process starts

## 1.0-second viewport

- **Requested frames per range:** 10
- **Cold runs:** 5; frames ready: 50/50; FFmpeg process starts: 50; max concurrent processes: 2
- **Cold time to first frame-ready thumbnail:** p50 79.8 ms; p95 81.4 ms; n=5
- **Cold time to complete range:** p50 442.8 ms; p95 447.8 ms; n=5
- **Queue wait per request:** p50 168.0 ms; p95 360.5 ms; n=50
- **FFmpeg process-start call:** p50 2.1 ms; p95 3.8 ms; n=50
- **FFmpeg process run:** p50 79.0 ms; p95 118.3 ms; n=50
- **Bitmap decode/copy:** p50 0.2 ms; p95 0.3 ms; n=50
- **Decoded PTS error:** p50 20.0 ms; p95 40.0 ms; n=50
- **FFmpeg image output:** p50 37.1 KiB; p95 37.1 KiB; n=50
- **PTS samples unavailable:** 0
- **Cold failures / stale discards:** 0 / 0
- **Warm cache:** 0.0 ms total; 10/10 cache hits; 0 FFmpeg process starts

## Rapid range-change scenario

Three ranges were scheduled with 75 ms between them (0.5 s, 1 s, 0.5 s). Superseded batches: 2; cancelled requests: 3; process starts: 15; max concurrent processes: 2; stale frames discarded: 1.
Final range: 9/9 frames ready in 448.9 ms; 0 failures.

