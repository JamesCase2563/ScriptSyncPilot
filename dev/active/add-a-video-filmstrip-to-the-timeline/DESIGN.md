# Video Filmstrip Extraction and Display

**Issue** · [#78 — Add a Video Filmstrip to the Timeline](https://github.com/JamesCase2563/ScriptSyncPilot/issues/78)

**Status** · Decision recorded

## Decision 1 — extraction strategy

Use a persistent FFmpeg thumbnail worker for filmstrip extraction. Keep mpv as the playback/navigation authority, but do not use mpv screenshots as the thumbnail-generation mechanism.

The responsibilities should remain separate:

- FFmpeg extracts timestamped, low-resolution thumbnail frames.
- The editor caches and paints those frames beside the timeline.
- mpv IPC remains responsible for seeking or navigating playback when a thumbnail is selected.

This decision is accepted for implementation. FFmpeg should be run as a long-lived worker for the current media file, with bounded request queues, cancellation, visible-range prefetch, and explicit process disposal. The worker should not launch one process per thumbnail.

## Options considered

| Option | Advantages | Drawbacks |
| --- | --- | --- |
| mpv screenshots over IPC | Reuses the already decoded video and stays aligned with mpv. | Couples extraction closely to mpv; screenshot commands are oriented around the current playback frame and may involve file output and IPC timing. |
| One FFmpeg process per thumbnail | Flexible and independent of mpv. | Process startup and random seeking would be too expensive for a visible filmstrip. |
| Persistent FFmpeg worker | Decoupled from mpv, efficient for visible ranges, and supports bounded cancellation and concurrency. | Adds an FFmpeg dependency and worker lifecycle. |
| Embedded FFmpeg/libavcodec | Maximum control and potentially high performance. | Adds substantial dependency, packaging, and implementation complexity. |
| Windows Media Foundation | Native Windows integration and no separate media framework. | Codec availability and frame-seeking behavior depend on installed Windows components; integration is more complex than it first appears. |
| DirectShow | Broad historical Windows compatibility. | Legacy technology with difficult lifecycle and compatibility behavior; not recommended for new work. |
| LibVLC | Mature media support and frame extraction capabilities. | Adds a large native runtime and a second media/playback stack alongside mpv. |
| GStreamer | Powerful pipelines, filtering, and streaming support. | Windows deployment and plugin management add significant complexity. |
| OpenCV video backends | Useful image-processing ecosystem and convenient frame manipulation. | Decoder/backend availability varies; it is not ideal as the primary media-decoding contract. |
| Pre-generated storyboard | Very fast during editing after preprocessing; extraction work is separated from interactive use. | Requires an explicit preprocessing step and can become stale when media changes. |

FFmpeg should process a contiguous visible time range and sample frames from that decode rather than launching a random seek for every thumbnail. The worker should stream fixed-size image results back to the editor, use a bounded request queue, and cancel obsolete ranges when the user scrolls, zooms, changes media, detaches, or closes the editor.

mpv's JSON IPC remains the appropriate path for playback commands and selected-frame navigation. The mpv manual documents JSON IPC as an external-control mechanism; FFmpeg provides the filtering and scaling primitives needed for thumbnail generation.

- [mpv reference manual](https://mpv.io/manual/stable/)
- [FFmpeg filters documentation](https://ffmpeg.org/ffmpeg-filters.html)

## Thumbnail zoom

Separate timeline zoom from thumbnail display zoom:

- Timeline zoom controls timestamp density and which frames are visible.
- Thumbnail display zoom controls how much of each image is shown inside its fixed tile.

At the default display zoom, render the full aspect-preserving frame. At higher display zoom, render a centered crop from the cached frame so each visible thumbnail shows a larger portion of the scene. Keep the full decoded thumbnail in the cache; changing display zoom must not trigger new FFmpeg extraction.

A future enhancement may allow horizontal or vertical crop positioning. The first implementation should use centered cropping to keep the interaction predictable and bounded.

## Initial implementation shape

1. Define a frame result containing media identity, timestamp, image payload, dimensions, and request generation.
2. Add a persistent FFmpeg worker with bounded concurrency, cancellation, and explicit process disposal.
3. Decode only the visible timeline range plus a small prefetch margin.
4. Cache full thumbnail images with bounded capacity and deterministic disposal.
5. Paint thumbnails using timeline coordinates and an independent display-crop setting.
6. On thumbnail selection, use the existing mpv pause/seek lifecycle without editing the script.

## Constraints

- Do not decode the entire movie up front.
- Do not let thumbnail extraction block timeline editing or keyboard input.
- Do not allow stale results from an old media file, session, or visible range to appear.
- Do not make filmstrip selection create or modify actions; that belongs to Issue #79.
- Record FFmpeg version, extraction settings, media/container details, cache limits, and responsiveness observations in `VERIFICATION.md`.
