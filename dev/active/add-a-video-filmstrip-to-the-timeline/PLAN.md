# Add a Video Filmstrip to the Timeline

**Issue** · [#78 — Add a Video Filmstrip to the Timeline](https://github.com/JamesCase2563/ScriptSyncPilot/issues/78)

**Status** · Planned

**Affected project** · FunscriptEditor, with Common/mpv integration only if needed

Let authors inspect sampled video frames alongside the funscript timeline and navigate to a selected frame without requiring playback to be running. This is the first independently useful part of the broader [filmstrip-assisted point authoring epic](https://github.com/JamesCase2563/ScriptSyncPilot/issues/77); point creation from a selected frame remains Issue #79.

## Scope and behavior

- Show a timestamp-aligned filmstrip associated with the timeline.
- Request only thumbnails needed for the visible time range and current zoom level.
- Cache thumbnails with bounded memory and discard/reuse entries as the visible range changes.
- Selecting a thumbnail pauses/seeks to its timestamp through the existing playback/session path.
- Selection exposes the associated timestamp but does not create or modify script actions.
- Preserve timeline zoom, script content, selection, history, and dirty state when browsing frames.
- Handle missing media, unsupported extraction, malformed frames, slow extraction, and mpv/player detachment without blocking ordinary timeline editing.
- Keep the filmstrip optional and visually subordinate to the script track; it must not obscure action points, playhead, value bar, or scrollbar interaction.

## Settled decisions

- Use a persistent FFmpeg thumbnail worker for extraction. Keep mpv responsible for playback and selected-frame seeking; do not use mpv screenshots as the filmstrip extraction path.
- Use 16:9 thumbnail images with a minimum target of approximately 130×73px and an initial filmstrip row of approximately 84–90px. Preserve SBS usability by cropping the selected eye to 16:9 before scaling rather than shrinking the full side-by-side frame into one tile.
- Use an explicit filmstrip layout choice of `No SBS`, `Left`, `Right`, `Top`, or `Bottom`; default to `No SBS` and remember only the last global choice, not per-movie preferences.
- Place the filmstrip below the waveform; use fixed 130×73px tiles, an 88px row, 6px spacing, 5px vertical padding, a 2px selection border/overlay with timestamp affordance, and horizontal scrolling at narrow widths.
- Sample the visible timeline range with a small prefetch margin; prioritize the playhead/selected frame within that range without making it the range anchor.
- Add a standard Tab-reachable SBS dropdown near the filmstrip, persist the last global choice in `EditorSettings`, and support `No SBS`, `Left`, `Right`, `Top`, and `Bottom` by cropping the selected half and stretching it to 16:9.
- Use frame-accurate extraction only for the initial implementation, preserving exact decoded frame timestamps/frame identity for every selectable thumbnail. If performance is insufficient, investigate approximate stable-bucket overview thumbnails later as an optional fallback.
- Use generation-based cancellation and stale-result suppression for media/range changes, with a bounded active request and small prefetch queue.
- Preserve the player’s pause state when a thumbnail is selected: seek exactly without toggling playback.
- Treat FFmpeg as an optional dependency: detect/configure it, persist a global thumbnail preference, and keep the editor fully usable when thumbnails are disabled or unavailable.

## Remaining implementation decisions

No product decisions remain open for the initial filmstrip scope.

## Milestones

### 1. Establish the media-frame contract

- [x] Inspect the current mpv/session and editor lifecycle APIs for an appropriate timestamped-frame request path. The existing session exposes playback state/seeks but not arbitrary frame images; the persistent FFmpeg worker will receive the editor’s selected video path, while mpv remains the exact-seek authority.
- [x] Select and document the supported extraction strategy, required external capabilities, and failure contract: use a persistent FFmpeg worker with bounded requests and cancellation; mpv remains the playback/navigation authority.
- [x] Define a small frame model containing timestamp, image payload/reference, dimensions, and source/session identity.
- [x] Define cancellation, stale-result, detach, replacement, and disposal behavior before adding UI state: use request generations, cancellation, bounded queueing, and current-state validation before accepting results.
- [x] Define FFmpeg discovery/configuration, the global enable setting, and unavailable/failure UI without coupling ordinary timeline editing to the worker.

### 2. Add bounded thumbnail loading and caching

- [x] Implement a bounded cache keyed by media identity and normalized timestamp/sample interval.
- [x] Schedule only visible or near-visible frame requests, with cancellation and bounded concurrency.
- [x] Support bounded frame-accurate requests and preserve exact PTS/frame metadata for every selectable thumbnail.
- [x] Coalesce duplicate requests and discard results from obsolete media/session/range generations. Requests now include range generation metadata, duplicate work is removed before dispatch, superseded batches are cancelled, and callbacks can reject late results after cancellation.
- [x] Keep image ownership/disposal explicit so repeated zooming and scrolling cannot leak bitmaps. Filmstrip frames are owned by the cache, and replacement, eviction, clear, and disposal release their bitmaps exactly once.
- [x] Add deterministic tests for cache hits, eviction, request coalescing, cancellation, stale results, failures, and disposal.

### 3. Integrate the filmstrip with the timeline

- [x] Add the filmstrip row without changing existing script-track coordinate semantics or keyboard routing. The dedicated non-focusable filmstrip surface is docked below the existing timeline control; timeline input and coordinate calculations remain local to `TimelineControl`.
- [x] Keep thumbnails aligned through zoom, horizontal scrolling, duration changes, and media replacement. The filmstrip receives the timeline’s view start, pixels-per-second, and duration through a dedicated view-change event and uses the same time-to-client transform.
- [x] Render loading, unavailable, and failed-frame states without blocking points, playhead, value bar, or scrollbar use. Filmstrip status is rendered in its separate passive control and does not intercept timeline input.
- [x] Preserve responsive interaction under rapid scrolling/zooming and bounded memory under long media. Filmstrip repaint requests use WinForms invalidation coalescing, while per-frame visual state is capped at 1024 entries and evicts the least relevant state outside the current viewport.
- [x] Add focused WinForms rendering/layout and coordinate-alignment tests.
- [x] Connect the FFmpeg worker and request scheduler to the filmstrip cache, render cached `FilmstripFrame.Image` objects, and transition tiles from loading to ready or failed.

### 4. Add frame selection and navigation

- [x] Select a frame with clear visual feedback and expose its exact timestamp. Filmstrip selection uses the cached frame metadata, draws a highlight and timestamp label, and exposes the exact value through `FrameSelected`.
- [x] Move the timeline marker and seek target from the selected frame's exact timestamp metadata, not from a rounded screen-coordinate estimate. Selection calls `SetPlayheadAtFollowAnchor` and the existing seek path with the cached frame timestamp.
- [x] Route selection through the existing mpv pause/seek/session lifecycle APIs. Filmstrip selection calls the existing session-aware seek path, including paused-seek verification, cancellation, detach, replacement, and error handling.
- [x] Define and test behavior for paused, playing, detached, failed, and replaced sessions, preserving the player’s pause state during exact thumbnail seeks.
- [x] Ensure selection alone does not edit the script, selection state, undo history, or dirty state. Filmstrip selection only raises `FrameSelected` and updates the playhead/seek target; it does not call script mutation or history APIs.
- [x] Leave explicit point creation/update integration for Issue #79. Filmstrip selection remains navigation-only in Issue #78.

### 5. Contain extraction stalls and harden lifecycle safety

These remediation tasks are ordered to address the high-severity startup/zoom risks before final verification.

- [x] M5.1 Add a conservative fallback request budget of 64 frames per visible range, derive sampling from fixed 130px tiles, and make the planner yield capped visible requests instead of constructing an unbounded range array.
- [x] M5.2 Debounce rapid viewport changes by approximately 75ms, cancel superseded debounce/request generations, prioritize visible requests, and add only a small bounded prefetch set.
- [x] M5.3 Bound loading-state updates and replace per-frame distance sorting with an incremental bounded queue/set so rapid zooming and scrolling do not perform repeated UI-thread sorting.
- [x] M5.4 Make FFmpeg cancellation terminate the process tree, drain stdout and stderr concurrently, and use a hard cleanup timeout. Add a deliberately slow-decoder cancellation test.
- [x] M5.5 Apply SBS cropping and 130×73 scaling in FFmpeg before bitmap decoding, use a declared 32bpp presentation format, and verify that output dimensions are bounded.
- [x] M5.6 Add a byte-budgeted cache in addition to the entry-count limit, with LRU eviction until both limits are satisfied. Add tests proving byte-budget eviction happens before the count limit.
- [x] M5.7 Synchronize cache lookup, LRU movement, replacement, eviction, and disposal. Introduce a short-lived cache lease or immutable render snapshot so painting cannot race bitmap disposal; add concurrent cache tests.
- [x] M5.8 Add an idempotent pipeline source-reset API that cancels active work, increments source generation, clears cache/control state, and rejects stale results at both pipeline and UI publication boundaries.
- [x] M5.9 Remove independent live-frame ownership from `FilmstripControl`; retain only a bounded viewport snapshot with source/cache generation validation and explicit lease release.
- [x] M5.10 Centralize filmstrip invalidation in `MainForm` for thumbnail disablement, FFmpeg failure, media replacement, detach/session replacement, and close. Keep cancellation/status updates separate from mpv and timeline state.

### 6. Integrate range extraction into the editor

The benchmark-proven one-process visible-range extractor is the selected candidate. It must become an editor-facing path before the process-per-frame baseline is removed. A persistent worker remains an optional implementation detail only if range extraction cannot meet the editor lifecycle requirements without it.

- [x] M6.1 Adapt the range-extraction prototype into an editor-facing extractor that returns decoded frames, verified PTS/frame identity, and per-frame failure information instead of benchmark-only metrics.
- [x] M6.2 Connect range extraction to `FilmstripFramePipeline`, the shared bounded cache, lease publication, `FilmstripControl`, and the existing source/range generation lifecycle. Preserve bounded requests, cancellation, stale-result rejection, and non-blocking timeline/playback behavior.
- [x] M6.3 Preserve malformed-output handling, fixed presentation dimensions, SBS configuration, media replacement, restart/cleanup, and exact frame-selection timestamps through the integrated path.
- [x] M6.4 Add editor-level integration tests for range publication, cache ownership, rapid viewport replacement, cancellation, source reset, failures, and disposal.
- [x] M6.5 Repeat the baseline comparison through the editor path, including Release tests/build, manual smoke testing, first-frame/range completion, PTS accuracy, process/concurrency bounds, and memory/lease behavior. The opt-in reference-media comparison completed and is recorded in `VERIFICATION.md`; keep M6.6 separate because the baseline is still useful for comparison.
- [x] M6.6 Retire the process-per-frame fallback after the integrated candidate passed M6.4–M6.5. The editor and benchmark projects no longer include the process-per-frame implementation; the complete source and comparison tests are archived outside the solution under `dev/archive/add-a-video-filmstrip-to-the-timeline/process-per-frame-baseline/`.

### 7. Verify and close

- [x] Run focused editor/media tests, the Release build, and the complete Release solution suite.
- [x] Manually verify alignment, zoom/scroll behavior, frame selection, pause/seek behavior, failures, detach/reattach, and long-media responsiveness. Results and the known reverse-playback choppiness are recorded in `VERIFICATION.md`.
- [x] Record Windows, mpv, media/container, extraction strategy, test counts, performance observations, and known limitations in `VERIFICATION.md`.
- [x] Update editor architecture and keyboard/mouse documentation as implemented.
- [ ] Record the implementation PR and archive the work folder when complete.

### 8. Investigate thumbnail crop positioning

- [ ] M8.1 Investigate whether authors benefit from horizontal or vertical crop positioning when thumbnail display zoom is greater than 1×.
- [ ] M8.2 Record the decision and, if useful, add a bounded crop-position control while retaining centered cropping as the default and fallback.
- [ ] M8.3 Verify that crop-position changes repaint cached thumbnails without triggering new FFmpeg extraction, increasing cache size, or affecting timeline timestamps.

### 9. Evaluate the conditional reduced-density overview fallback

- [ ] M9.1 If frame-accurate extraction is too slow in verification, investigate a lower-density overview that selects one representative decoded frame per stable time bucket instead of extracting every source frame.
- [ ] M9.2 Document the performance and accuracy tradeoffs, and keep overview frames visibly distinct from exact frames.
- [ ] M9.3 Do not treat an overview frame as an exact frame target; request and verify its exact source frame before any exact-frame navigation or authoring action.

### 10. Investigate frame-accurate detail mode

- [ ] M10.1 Prototype and evaluate a detail mode that extracts every source video frame within the visible waveform range as the author zooms in until individual thumbnails are readable.
- [ ] M10.2 Retain exact PTS/frame metadata, cancellation, and hard bounds for frame count, memory, and extraction time.
- [ ] M10.3 Document whether the detail mode should be integrated based on usability, performance, and resource-bound results.
