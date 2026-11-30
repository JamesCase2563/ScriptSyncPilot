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
- Use 6px horizontal spacing, 4–6px vertical padding, an 84–90px row, a 2px selection border with a subtle overlay and timestamp affordance, and horizontal scrolling at narrow widths; never shrink thumbnails below 130px.

## Remaining decisions to settle before implementation

- Define any remaining implementation details for the settled row spacing, selected-frame styling, narrow-window behavior, and configured SBS eye choice; the product decisions are recorded above.
- Decide whether extraction requests are keyed by exact frame timestamp or a stable sampling interval derived from zoom.
- Define cancellation and stale-result rules when the user scrolls, zooms, changes media, detaches, or closes the editor.
- Decide whether frame selection pauses an already-playing session or only seeks while preserving its prior pause state.

## Milestones

### 1. Establish the media-frame contract

- [ ] Inspect the current mpv/session and editor lifecycle APIs for an appropriate timestamped-frame request path.
- [x] Select and document the supported extraction strategy, required external capabilities, and failure contract: use a persistent FFmpeg worker with bounded requests and cancellation; mpv remains the playback/navigation authority.
- [ ] Define a small frame model containing timestamp, image payload/reference, dimensions, and source/session identity.
- [ ] Define cancellation, stale-result, detach, replacement, and disposal behavior before adding UI state.

### 2. Add bounded thumbnail loading and caching

- [ ] Implement a bounded cache keyed by media identity and normalized timestamp/sample interval.
- [ ] Schedule only visible or near-visible frame requests, with cancellation and bounded concurrency.
- [ ] Coalesce duplicate requests and discard results from obsolete media/session/range generations.
- [ ] Keep image ownership/disposal explicit so repeated zooming and scrolling cannot leak bitmaps.
- [ ] Add deterministic tests for cache hits, eviction, request coalescing, cancellation, stale results, failures, and disposal.

### 3. Integrate the filmstrip with the timeline

- [ ] Add the filmstrip row without changing existing script-track coordinate semantics or keyboard routing.
- [ ] Keep thumbnails aligned through zoom, horizontal scrolling, duration changes, and media replacement.
- [ ] Render loading, unavailable, and failed-frame states without blocking points, playhead, value bar, or scrollbar use.
- [ ] Preserve responsive interaction under rapid scrolling/zooming and bounded memory under long media.
- [ ] Add focused WinForms rendering/layout and coordinate-alignment tests.

### 4. Add frame selection and navigation

- [ ] Select a frame with clear visual feedback and expose its exact timestamp.
- [ ] Route selection through the existing mpv pause/seek/session lifecycle APIs.
- [ ] Define and test behavior for paused, playing, detached, failed, and replaced sessions.
- [ ] Ensure selection alone does not edit the script, selection state, undo history, or dirty state.
- [ ] Leave explicit point creation/update integration for Issue #79.

### 5. Verify and close

- [ ] Run focused editor/media tests, the Release build, and the complete Release solution suite.
- [ ] Manually verify alignment, zoom/scroll behavior, frame selection, pause/seek behavior, failures, detach/reattach, and long-media responsiveness.
- [ ] Record Windows, mpv, media/container, extraction strategy, test counts, performance observations, and known limitations in `VERIFICATION.md`.
- [ ] Update editor architecture and keyboard/mouse documentation as implemented.
- [ ] Record the implementation PR and archive the work folder when complete.

### Optional investigation — crop positioning

- [ ] Investigate whether authors benefit from horizontal or vertical crop positioning when thumbnail display zoom is greater than 1×.
- [ ] If useful and bounded, optionally add a simple crop-position control while retaining centered cropping as the default and fallback.
- [ ] Verify that crop-position changes repaint cached thumbnails without triggering new FFmpeg extraction, increasing cache size, or affecting timeline timestamps.
