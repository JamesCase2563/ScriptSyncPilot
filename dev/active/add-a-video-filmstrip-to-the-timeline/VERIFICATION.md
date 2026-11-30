# Add a Video Filmstrip to the Timeline — Verification

**Issue** · [#78 — Add a Video Filmstrip to the Timeline](https://github.com/JamesCase2563/ScriptSyncPilot/issues/78)

**Status** · Planned; verification is pending implementation.

## Acceptance checks

- [ ] A filmstrip is visible beside the timeline and remains timestamp-aligned with the script track during zoom and horizontal scrolling.
- [ ] Thumbnails are sampled on demand for the visible range rather than decoding the entire movie up front.
- [ ] Cache size, in-flight work, and image ownership are bounded during repeated scrolling and zooming.
- [ ] Duplicate visible-range requests are coalesced, and stale results cannot appear after media/session/range replacement.
- [ ] Selecting a thumbnail identifies an unambiguous timestamp and navigates mpv through the existing session path.
- [ ] Selection behavior is correct while paused and playing, and does not unexpectedly create or modify script actions.
- [ ] Detach, reattach, media replacement, unavailable media, extraction failure, cancellation, and editor close leave no stale frame or leaked image state.
- [ ] Existing points, playhead, value bar, scrollbar, zoom, keyboard shortcuts, undo/redo, selection, and dirty state remain correct.
- [ ] Long media and rapid zoom/scroll remain responsive enough for normal authoring; any accepted limitations are recorded.

## Focused automated tests

- [ ] Frame request contract and timestamp normalization.
- [ ] Cache hit, eviction, bounded capacity, and bitmap disposal.
- [ ] Request coalescing, cancellation, stale-generation suppression, and failure recovery.
- [ ] Timeline coordinate alignment through zoom, scroll, duration updates, and media replacement.
- [ ] Frame selection behavior and pause/seek command ordering.
- [ ] No script/history/dirty-state mutation from browsing or selecting a frame.
- [ ] Native focus and keyboard behavior outside the timeline remains unchanged.

## Manual smoke test

Use FunscriptEditor on Windows with mpv, a local video with visible motion changes, and a script containing several points.

1. Open the video and confirm thumbnails appear without requiring playback to start.
2. Zoom and scroll across the timeline; confirm thumbnails stay aligned with time and do not drift from the playhead or script points.
3. Select thumbnails while paused and playing; confirm the selected timestamp is clear and mpv navigates as documented.
4. Confirm selecting/browsing frames does not create points, alter existing actions, change undo/redo, or dirty the script.
5. Test a missing/unavailable video, extraction failure, detach/reattach, media replacement, and editor close while thumbnails are loading.
6. Exercise a long video and rapid zoom/scroll; record responsiveness, cache behavior, and any visible loading or frame gaps.

## Commands and results

Run from the repository root after implementation:

```powershell
dotnet test src/tests/ScriptSyncPilot.FunscriptEditor.Tests/ScriptSyncPilot.FunscriptEditor.Tests.csproj --configuration Release --filter "FullyQualifiedName~Filmstrip|FullyQualifiedName~Timeline" --verbosity minimal
dotnet build src/ScriptSyncPilot.slnx --configuration Release --verbosity minimal
dotnet test src/ScriptSyncPilot.slnx --configuration Release --no-build --blame-hang-timeout 2m --verbosity minimal
git diff --check
```

Record test counts, Windows/.NET/mpv versions, media/container details, extraction strategy, manual results, performance observations, and unresolved limitations here.
