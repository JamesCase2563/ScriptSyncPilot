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

The plan requires evaluating horizontal or vertical crop positioning. Centered cropping remains the default; any positioning control must remain bounded and repaint cached frames without triggering extraction.

## Decision 3 — frame-accurate extraction

The initial implementation uses frame-accurate extraction only. Every selectable thumbnail carries exact media timestamp/frame identity, and clicking a frame seeks to that stored timestamp and moves the marker to that exact authoring location.

Prefer decoding one bounded contiguous range and returning PTS/frame-index metadata rather than launching one FFmpeg process per frame. Keep the requested range bounded so frame-accurate extraction cannot make the worker unbounded.

If frame-accurate extraction proves too slow during verification, approximate overview thumbnails derived from stable time buckets may be investigated as an optional performance fallback. They must remain visibly distinct from exact selectable frames and must never silently become authoring targets.

## Decision 4 — cancellation, stale results, and pause state

- Assign a monotonically increasing generation to each media/range request. Cancel the previous request when the visible range, zoom, media, SBS choice, or editor lifecycle makes it obsolete.
- Keep at most a bounded active request and a small prefetch queue. Accept results only when their generation, media identity, and request parameters still match the current state; discard stale results without repainting.
- Reuse cached frames that remain valid for the current media and extraction settings. Dispose obsolete worker processes and image payloads.
- Preserve the player’s pause state when a thumbnail is selected: a paused player remains paused, and a playing player continues playing after the exact seek. Selection never toggles play/pause or edits the script.

## M1.1 investigation — current timestamp/frame boundary

The current `MpvSession` API exposes position, duration, pause, speed, frame-rate observations, absolute/relative seeks, and frame stepping. It does not expose an arbitrary timestamp-to-image/frame request, and the existing screenshot behavior would be tied to mpv's current rendered frame rather than a bounded filmstrip extraction request.

`MainForm` owns the media path in the video-path control, launches mpv with that path when it owns the player, and attaches to an existing IPC pipe when another player owns playback. Attach/detach and session replacement are guarded by the existing playback transition gate and lifetime cancellation token; queued callbacks are accepted only for the current session.

Decision: the filmstrip worker receives the selected video path from the editor and extracts frames independently through the persistent FFmpeg worker. `MpvSession` remains responsible only for exact playback navigation after a thumbnail is selected, using the existing seek/lifecycle path. No second image-extraction command is added to the mpv session API.

## Decision 5 — optional FFmpeg dependency

FFmpeg is an optional enhancement, not a hard runtime dependency. The editor must remain fully usable for script editing, playback, seeking, and existing keyboard controls when FFmpeg is unavailable or disabled.

- Add a global `Enable video thumbnails` setting.
- Detect the configured FFmpeg executable at startup or when the filmstrip is enabled.
- Default thumbnails to enabled when FFmpeg is available; otherwise start disabled with a non-blocking explanation.
- Provide a clear unavailable state and allow the user to configure or retry the FFmpeg executable.
- If FFmpeg disappears or fails while running, disable/hide the filmstrip gracefully without disrupting the timeline or mpv session.
- Persist the preference globally, not per movie.

## Decision 2 — filmstrip size and aspect ratio

Use a 16:9 thumbnail tile with a minimum image size of approximately **130×73 pixels**. This rounds to the requested roughly 130×75px visible minimum while preserving the movie aspect ratio. The filmstrip row should initially be approximately **84–90px high**, allowing the image plus a small vertical inset, selection outline, and timestamp/selection affordance without reducing the image below the minimum size.

The tile width should not be reduced below 130px on the normal 1920×1080, 55-inch-at-4m workflow. If the window becomes narrower, prefer horizontal scrolling or fewer visible samples over shrinking thumbnails below the minimum. A user-controlled larger thumbnail size may be added later.

For stereo sources, do not scale the complete two-eye image into a 16:9 tile: that would make each eye unnaturally narrow. The extraction/display pipeline should crop the selected eye region to a 16:9 frame before scaling to the tile. SBS/layout correction is opt-in; ordinary single-view video is the default.

## Layout and SBS decisions

### Row spacing

- **Compact:** 2–4px gaps and 4px outer padding. Maximizes thumbnail count but can feel crowded.
- **Comfortable:** 6–8px gaps and 6px outer padding. Easier to distinguish and select frames; recommended.
- **Card-style:** 10–12px gaps with labels beneath each thumbnail. Clear, but consumes too much timeline height.

Decision: use 6px horizontal spacing, 4–6px vertical padding, and an 84–90px filmstrip row.

### Selected-frame styling

- **Accent border only:** Minimal distraction, but potentially hard to see.
- **Accent border plus translucent overlay:** Clear while preserving the image; recommended.
- **Enlarged selected thumbnail:** More obvious, but can disrupt alignment and cause layout movement.
- **Border plus timestamp label:** Best for authoring accuracy when combined with a tooltip or small timestamp label.

Decision: use a 2px accent border, a subtle overlay, and a visible timestamp tooltip or compact label. Selection must never modify the script by itself.

### Narrow-window behavior

- Shrinking below 130px preserves visible quantity but violates the minimum visibility target.
- Keeping 130px minimum and horizontally scrolling preserves usability; recommended.
- Reducing sample density preserves the visible time range but can make context sparse.
- Hiding the filmstrip below a minimum window width is simple, but loses the feature.

Decision: keep thumbnails at least 130px wide, use horizontal scrolling, and reduce sample density rather than shrinking tiles.

### SBS eye choice

- **No SBS correction:** Treat the source as an ordinary video; this is the default.
- **Left eye:** Crop the left half of a side-by-side source.
- **Right eye:** Crop the right half of a side-by-side source.
- **Top eye:** Crop the top half of a top-and-bottom source.
- **Bottom eye:** Crop the bottom half of a top-and-bottom source.
- **Both eyes side-by-side:** Preserve source information but make each eye too narrow for a 130×73 tile; not planned initially.
- **Automatic detection:** Convenient, but unreliable across containers and player configurations; not planned initially.

Recommended initial behavior: provide an explicit `No SBS`, `Left`, `Right`, `Top`, and `Bottom` choice. Default to `No SBS`, persist the last global choice for the editor, and do not introduce per-movie preference storage yet.

## Initial implementation shape

1. Define a frame result containing media identity, timestamp, image payload, dimensions, and request generation.
2. Add a persistent FFmpeg worker with bounded concurrency, cancellation, and explicit process disposal.
3. Decode bounded frame-accurate ranges and return exact PTS/frame metadata.
4. Cache full thumbnail images with bounded capacity and deterministic disposal.
5. Paint thumbnails using timeline coordinates and an independent display-crop setting.
6. On thumbnail selection, use the exact frame timestamp metadata with the existing mpv pause/seek lifecycle without editing the script.

## Implementation decisions

1. Place the filmstrip directly below the existing script waveform/track inside `TimelineControl`, above the timeline scrollbar and footer controls.
2. Start with fixed 130×73px image tiles, an 88px filmstrip row, 6px horizontal spacing, and 5px vertical padding. Keep these as named constants so they can be adjusted without changing the extraction contract.
3. Paint the selected frame with a 2px system-highlight/accent border, a subtle translucent overlay, and a compact timestamp label or tooltip. Keep the selected state independent from script-action selection.
4. Sample thumbnails for the visible timeline range, with a small prefetch margin on both sides. The playhead/selected frame may receive priority within that range, but it does not redefine the requested range.
5. At narrow widths, preserve the 130px minimum tile width and allow horizontal scrolling. Reduce sampling density rather than shrinking tiles.
6. Add a compact SBS layout dropdown near the filmstrip row. It uses standard WinForms focus, tab order, and dropdown keyboard behavior.
7. Persist the last global SBS layout choice in `EditorSettings`; do not add per-movie preference storage.
8. For `Left`, `Right`, `Top`, and `Bottom`, crop the corresponding half of the source frame and stretch that crop to the 16:9 tile. `No SBS` passes the source frame through the normal 16:9 thumbnail scaling path.
9. Do not add special handling for unusual aspect ratios or invalid SBS media in the first implementation. Use the normal failure/placeholder path and revisit only if real media exposes a problem.
10. The SBS dropdown is reachable by Tab and otherwise follows standard Windows Forms behavior; no additional custom shortcut is required.

## Constraints

- Do not decode the entire movie up front.
- Do not let thumbnail extraction block timeline editing or keyboard input.
- Do not allow stale results from an old media file, session, or visible range to appear.
- Do not make filmstrip selection create or modify actions; that belongs to Issue #79.
- Record FFmpeg version, extraction settings, media/container details, cache limits, and responsiveness observations in `VERIFICATION.md`.
