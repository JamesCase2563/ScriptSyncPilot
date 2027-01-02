# Concurrency improvement suggestion

## Recommendation

Use a serialized, non-reentrant playback dispatcher as the single owner for playback workflow state and command admission. A `SynchronizationContext` alone is not enough: its contract must ensure callbacks run one at a time, without nested state transitions, and tests must use the same contract. Never block the dispatcher on player I/O.

Keep player I/O asynchronous. Adapter observations and operation completions return to the playback dispatcher before they change workflow state or publish a result. The session then sends immutable snapshots to views on the UI owner context. Playback remains behind `IEditorPlaybackAdapter` so another player can be added later.

## Why

The concurrency comments describe the same gap in several forms: playback fields are mutated from the owner thread, worker continuations, and adapter callbacks. Locks protect individual reads and writes, but a check followed by a later transport call or notification can still be overtaken. Generations and cancellation tokens then have to repair ordering separately in each path. Confine workflow state and copied player observations to one dispatcher, while defining transport and lifecycle ordering separately.

The recent seek and Delete findings also show that command ordering and view gesture freshness need explicit rules. Rejecting a stale completion cannot undo a transport command already sent, and an index from an old document must not be paired with a new document revision.

## Proposed rules

1. **Define the dispatcher contract.** Playback state is read and changed only by a serialized, non-reentrant dispatcher. Commands, observations, and completion messages enter it in order. It never waits synchronously for I/O. Test dispatchers must preserve the same ordering and non-reentrancy guarantees.
2. **Own copied observations.** The workflow applies adapter events and query results to its own state on the dispatcher. Snapshot creation reads only that owner-held state; it does not read properties backed by a live `MpvSession` or another adapter from the UI thread.
3. **Define transport queue semantics.** FIFO means writes reach the player in admission order; it does not require waiting for every player response before admitting the next write. State which operations can be coalesced. A superseded seek or speed may be removed only before it reaches the player; once written, its result is correlated and reconciled without erasing a newer target. Shutdown cancels queued work, cancels or retires in-flight work, and prevents further writes for the retired player generation.
4. **Scope operation identities.** Keep a player generation for replacement and separate IDs for overlapping seeks, speed changes, and other operation classes. A speed update must not invalidate a seek completion. Unsolicited player observations are ordered and reconciled against pending operations by the owner; they cannot silently replace a newer pending target.
5. **Keep lifecycle coordination explicit.** Attach, process ownership, replacement, detach, and shutdown use a lifecycle coordinator that cancels old operations and performs owned-process cleanup. They are not treated as ordinary adapter writes. Detaching from an external player never terminates that player. A failed attach retains its diagnostic after its own cleanup unless a later lifecycle request supersedes it.
6. **Publish one projection.** Build playback observations and command availability from one owner-held snapshot. Views only render that immutable snapshot.
7. **Bind gestures to their document.** A timeline gesture retains the document revision and action identity/index it began with. A document replacement cancels the gesture before selection or delete commands are formed.

## Migration outline

1. Inject a dispatcher with an explicit serialized, non-reentrant contract into the playback workflow. Add typed messages for commands, observations, completions, and lifecycle changes.
2. Move workflow state and copied adapter observations onto that dispatcher. Keep I/O asynchronous and ensure every completion returns as a message; do not hold a lock across I/O.
3. Specify and implement the adapter's FIFO write-admission contract. Define coalescing and cancellation behavior for seeks, speed changes, replacement, and shutdown.
4. Keep lifecycle transitions in a coordinator separate from normal adapter writes. Tie failures and cleanup results to the attach or lifecycle operation that produced them.
5. Replace scattered freshness checks with operation-type IDs handled by the owner. Preserve a player generation for replacement, and define how unsolicited observations interact with pending operations.
6. Add deterministic tests that pause between admission, player write, response, and owner processing. Assert that responses have been processed, not merely written to a pipe. Cover reentrant/newer seeks, relative seek and frame-step ordering, independent seek and speed completions, replacement during writes, stale errors, failed attach diagnostics, coalescing, unsolicited observations, external-player detach, owned-process cleanup, and shutdown.

## Completion criteria

- Every playback state mutation and copied player observation has one documented owner dispatcher; the dispatcher is serialized and non-reentrant in production and tests.
- Accepted writes reach the player in admission order, with documented coalescing and shutdown cancellation behavior.
- Stale completions and errors cannot change or report state for a replacement player.
- A valid failed-attach diagnostic is still delivered after that attach's cleanup.
- External player processes survive detach, and owned processes are terminated only by the current lifecycle owner.
- Operation identities are scoped so unrelated seek, speed, and transport completions do not invalidate each other.
- Playback snapshots and command availability describe the same generation.
- Unsolicited observations reconcile with pending operations under an explicit rule.
- Tests control admission, write, response, and completion processing without relying on timing sleeps.

## Scope boundary

This suggestion concerns playback orchestration and the existing timeline gesture boundary. It does not require moving timeline geometry, hit testing, zoom/pan, or rendering out of `TimelineControl`, and it does not add a player implementation or multi-player UI.
