# Concurrency improvement suggestion

## Recommendation

Use the editor session's owner `SynchronizationContext` as the single serialized owner for playback workflow state and command admission. Keep player I/O asynchronous, but require every observation and operation completion to return to that owner context before it changes workflow state or publishes a result.

This tightens the existing session boundary instead of introducing a second general-purpose actor. The UI still receives immutable session snapshots on its owner context, and playback remains behind `IEditorPlaybackAdapter` so another player can be added later.

## Why

The concurrency comments describe the same gap in several forms: playback fields are mutated from the owner thread, worker continuations, and adapter callbacks. Locks protect individual reads and writes, but a check followed by a later transport call or notification can still be overtaken. Generations and cancellation tokens then have to repair ordering separately in each path.

The recent seek and Delete findings also show that command ordering and view gesture freshness need explicit rules. Rejecting a stale completion cannot undo a transport command already sent, and an index from an old document must not be paired with a new document revision.

## Proposed rules

1. **One playback state owner.** `EditorPlaybackWorkflow` state is read and changed only on the session owner context. Public commands, adapter observations, and async completion messages enter that context before touching workflow state.
2. **Admit transport work in order.** When the owner accepts a seek, relative seek, frame step, speed, or direction command, it synchronously places that operation on an adapter-owned FIFO command queue before processing the next command. The adapter contract must make enqueue ordering explicit; starting an async method is not sufficient if its implementation can defer enqueue until after an await.
3. **Return completions as messages.** Each completion carries the playback generation and operation ID assigned at admission. The owner context checks both before changing state, raising errors, or publishing snapshots. Failed attachment reports are tied to their failed attach operation so cleanup does not erase a valid diagnostic.
4. **Publish one projection.** Build playback observations and command availability from one owner-thread snapshot. Views only render that snapshot.
5. **Bind gestures to their document.** A timeline gesture retains the document revision and action identity/index it began with. A document replacement cancels the gesture before selection or delete commands are formed.

## Migration outline

1. Inject an owner-context dispatcher into the playback workflow and add a small helper for posting typed completion/observation messages.
2. Move mutable playback state transitions onto that dispatcher. Keep adapter calls and process operations asynchronous, with no lock held across I/O.
3. Define the adapter's ordered command admission contract and route all seek, frame-step, speed, direction, attach, and shutdown operations through it.
4. Replace per-call lock/generation checks with one operation identity check at message handling. Keep a playback generation for player replacement and an operation ID for overlapping work within one player.
5. Add deterministic tests that pause between admission, adapter enqueue, and completion delivery. Cover reentrant/newer seeks, relative seek and frame-step ordering, replacement during writes, stale errors, failed attach diagnostics, speed acknowledgement, and shutdown.

## Completion criteria

- Every playback state mutation has one documented owner context.
- An accepted operation reaches the adapter in admission order.
- Stale completions and errors cannot change or report state for a replacement player.
- A valid failed-attach diagnostic is still delivered after that attach's cleanup.
- Playback snapshots and command availability describe the same generation.
- Tests control admission, enqueue, and completion ordering without relying on timing sleeps.

## Scope boundary

This suggestion concerns playback orchestration and the existing timeline gesture boundary. It does not require moving timeline geometry, hit testing, zoom/pan, or rendering out of `TimelineControl`, and it does not add a player implementation or multi-player UI.
