# FunscriptEditor Architecture

## Responsibilities

FunscriptEditor is a WinForms editor for standard funscript timestamp/position actions. Video playback/VR projection stays in mpv or an external player; the editor does not control Handy hardware.

- `EditorApplication` is the composition helper that creates one `EditorSession` and accepts injectable document/history, player adapter, process host, and view synchronization dependencies. The WinForms host retains and disposes its session.
- `EditorSession` is the sole application owner of the current `Funscript`, path, logical selection, Common `ActionHistory`, dirty/saved checkpoint, command admission, and immutable versioned state. It coordinates document, editing, and playback workflows and delivers state to registered views on their UI contexts, rejecting obsolete revisions and disposed or hidden views.
- `EditorEditingWorkflow` applies selection, insert, move, delete, replace, undo, and redo commands to the session's Common `Funscript` and `ActionHistory`. Document edits carry a document revision; stale commands are rejected.
- `EditorDocumentWorkflow` owns New/Open/Save admission and persistence outcomes. `MainForm` gathers paths and discard answers, while the workflow changes document/path/checkpoint only after an admitted successful operation. A successful save marks the revision that was persisted.
- `EditorPlaybackWorkflow` owns launch/attach/detach, player identity and generations, transport and seek ordering, delayed seek confirmation, speed ordering, cancellation, and owned-process cleanup. It depends on `IEditorPlaybackAdapter`; `MpvPlaybackAdapter` preserves the current Common `MpvSession` behavior. External players are detached, not terminated.
- `MainForm` owns WinForms composition, dialogs and prompts, translation of user input into explicit commands, settings UI/persistence, status/log presentation, and rendering published session state. Pattern generation/conflict planning remains coordinated here and its resolved candidate is applied through one revision-checked session edit command.
- `TimelineControl` renders published document/playback state and owns only view-local pixel geometry, hit testing, zoom/pan/follow, hover/readout, selection presentation, and transient drag/value previews. It sends semantic edit and navigation intent through explicit commands/events; it does not own the authoritative document or history.
- `TimelineWheelFilter` routes wheel zoom to the hovered timeline.
- `EditorSettings` retains the existing best-effort persistence format for paths, pipe configuration, display preferences, and pattern dialog values.

The session publishes immutable state records with separate document identity/revision and overall state revision. Playback-only updates reuse the document snapshot. Views may render state and supply explicit user input; control `Enabled`, text, and value properties are never application facts read by document, edit/history, or playback owners. Pattern planning remains the one documented workflow-coordination responsibility in MainForm; the final candidate still uses the same session edit/history path as other replacements.

## C4 Diagrams

### System context

```mermaid
C4Context
    title FunscriptEditor system context

    Person(editor, "Editor", "Creates and edits timestamp/position scripts")
    System(funscriptEditor, "FunscriptEditor", "WinForms script editor with optional video playback synchronization")
    System_Ext(common, "ScriptSyncPilot.Common", "Funscript model, action history, pattern utilities, and mpv IPC")
    System_Ext(player, "mpv or external player", "Plays video and reports transport state")

    Rel(editor, funscriptEditor, "Edits scripts and controls playback")
    Rel(funscriptEditor, common, "Uses document, history, pattern, and player IPC APIs")
    Rel(funscriptEditor, player, "Launches owned mpv or attaches over IPC")
```

### Application components

```mermaid
C4Component
    title FunscriptEditor application components

    Container_Boundary(editor, "FunscriptEditor WinForms application") {
        Component(mainForm, "MainForm", "WinForms view and host", "Collects UI input, owns dialogs/settings presentation, and renders session state")
        Component(timeline, "TimelineControl", "WinForms view", "Renders the timeline and owns pixel geometry, hit testing, viewport, and gesture previews")
        Component(composition, "EditorApplication", ".NET composition helper", "Creates one session with injectable dependencies")
        Component(session, "EditorSession", "Application state owner", "Owns document, path, selection, history, dirty checkpoint, command admission, and immutable state")
        Component(document, "EditorDocumentWorkflow", "Document workflow", "Admits New/Open/Save and commits successful persistence outcomes")
        Component(editing, "EditorEditingWorkflow", "Editing workflow", "Applies versioned edit, selection, undo, and redo commands")
        Component(playback, "EditorPlaybackWorkflow", "Playback workflow", "Owns player identity, transport, seek/speed ordering, cancellation, and process cleanup")
        Component(adapter, "MpvPlaybackAdapter", "IEditorPlaybackAdapter", "Adapts the current Common MpvSession behavior")
        Component(processHost, "SystemPlaybackProcessHost", "IPlaybackProcessHost", "Starts, checks, and terminates only editor-owned player processes")
    }

    Container_Ext(common, "ScriptSyncPilot.Common", ".NET library", "Funscript, ActionHistory, pattern utilities, and MpvSession")
    System_Ext(player, "mpv or external player", "Video playback process")

    Rel(mainForm, composition, "Creates session at application startup")
    Rel(mainForm, session, "Registers as view; sends commands; renders snapshots")
    Rel(timeline, session, "Registers as view; sends edit/navigation commands; renders snapshots")
    Rel(composition, session, "Creates one")
    Rel(session, document, "Coordinates document operations")
    Rel(session, editing, "Dispatches edit/history commands")
    Rel(session, playback, "Dispatches playback commands and publishes observations")
    Rel(document, common, "Loads and saves Funscript documents")
    Rel(editing, common, "Uses Funscript and ActionHistory")
    Rel(playback, adapter, "Sends transport commands and receives observations")
    Rel(playback, processHost, "Starts and cleans up owned player process")
    Rel(adapter, common, "Uses MpvSession IPC")
    Rel(adapter, player, "Connects over mpv IPC")
    Rel(processHost, player, "Launches or terminates editor-owned mpv")
    Rel(mainForm, common, "Uses PatternGenerator and PatternInsertionPlan")
```

## Movement-Speed Coloring and Readout

`TimelineControl` calculates adjacent segment measurements and uses the shared Common speed-color model for valid segments. The range is either Fit to script (all valid segments, P99) or a persisted manual range. Fit is recalculated on script load or explicit fit; editing, zooming, and scrolling do not change the current fitted range. Invalid-timing segments remain neutral. Color clamping affects only the color; it does not alter the reported speed.

The fixed-height readout reports script-space average speed at 1x. Its fixed columns show segment duration, absolute position distance, and average pp/s; point, value-preview, and drag contexts use incoming/outgoing rows. The legend uses the same square-root transfer and palette as segment drawing. `EditorSettings` owns the editor's independent settings JSON fields for enablement, scale mode, and manual minimum/maximum.

High-contrast adaptation remains in the editor: timeline segments use system highlight and outline colors, and the legend and preferences remain readable. Numeric values remain available when coloring is disabled or high contrast replaces the rainbow colors. These figures describe script data, not device capability or physical movement.

## Editing Contracts

Actions use milliseconds and 0-100 positions. Common preserves unknown root JSON properties. Empty/new documents are valid. Successful document edits publish a new document revision; the timeline refreshes its view-local duration, zoom, viewport, and scrollbar limits from the published snapshot.

The timeline spans the longer of media and script duration, with a 60-second minimum without media. Its scrollbar permits up to one viewport of overscroll before time zero and after the timeline's final time. It uses millisecond units for ordinary durations and scales them down for very long media/scripts to stay within WinForms' integer range. Deleting selection clears drag state. The right value bar inserts at the playhead and draws a hover guide across the visible graph.

## Keyboard Position Entry

With the timeline focused, eleven physical top-row scan codes insert positions at the current playhead: the key left of `1` sets 0%, `1` through `9` set 10-90%, and `0` sets 100%. These labels describe standard keyboard positions, not layout-dependent characters. Close-to-standard PC keyboards with Latin-like layouts are assumed; numpad insertion is not supported.

`TimelineControl.PreProcessMessage` uses `TryDecodePositionKey` to accept only unmodified, non-extended position-key messages before character translation. Accepted repeats are consumed without insertion using the message's previous-key-state flag; arrow navigation retains hold-repeat. Other controls, modifiers, and unrelated messages keep native processing.

Keyboard and value-bar entry share the timeline's `InsertPositionAtPlayhead` input path, which validates 0-100 and captures/clamps/rounds the playhead using the existing timestamp policy. The timeline dispatches an insert command with the current document revision; `EditorEditingWorkflow` applies it through Common's Funscript and ActionHistory. An existing timestamp is updated without duplicates; identical values do not create history or invalidate redo. The affected point is selected in session state and rendered by the timeline.

Middle-button dragging in the timeline pans the viewport horizontally without seeking or editing actions. Panning uses mouse capture, clamps to the extended viewport bounds, and updates the scrollbar; release, capture loss, or document loading ends it. Pan release and capture loss retain the playhead's resulting screen X as the follow anchor. Left-button point dragging and scrubbing retain their existing behavior.

## Playback Lifecycle

`TimelineControl` keeps a horizontal follow anchor in client coordinates, defaulting to the track center. Every eligible active-playback position update moves the viewport so the playhead remains at that X while the timeline scrolls at the observed movie-time rate; following does not change zoom, edit script actions, or issue seeks. The anchor may be outside the visible track, so playback continues scrolling even while the playhead line is offscreen. Panning updates the anchor to the playhead's resulting screen X. Timeline clicks/scrub movement use the pointer X, with scrub release establishing the final anchor. Zoom updates the anchor to the playhead's resulting screen X. Explicit point and time seeks preserve the current anchor, including while paused; passive paused position observations and pausing alone do not move the view. Paused relative transport/frame steps query mpv for the resulting position and align that explicit seek to the active anchor. The Center Playhead button places the playhead at track center and resets the anchor there. A translucent overlay marks viewport time outside the media duration, with a solid start boundary and dashed end boundary; these movie boundaries remain distinct from the longer script timeline when a script extends beyond its video.

Playback speed is controlled independently of funscript actions/history and media-time coordinates. The transport provides a 0.10-5.00x input in 0.05x steps and a 1x reset; the displayed rate follows mpv observations, including external changes and values outside the editor input range. Attaching preserves an external player's current rate; editor-launched mpv starts paused at 1x. Speed is not persisted or applied on reconnect. Queued observations and write failures are guarded by playback generation, adapter identity, and workflow lifetime.

Launch/attach transitions share a gate and disable connection buttons. `EditorPlaybackWorkflow` retains cancellation and checks lifecycle identity before publishing. Position/pause/duration/disconnect observations retain adapter identity, and queued session/view deliveries reject obsolete generations or revisions. Successful attachment refreshes current observed properties.

Shutdown disposes the session and playback workflow, clears published media observations, and terminates an owned player, not an externally managed player. Failed attachment and active-session disconnect reuse playback cleanup. MainForm owns only the accepted-close prompt and settings collection/persistence.

## Pattern Insertion

Edit > Insert Pattern generates candidates through Common's pure `PatternGenerator` in a modeless tool window and uses `PatternInsertionPlan` for conflict analysis and Stop/Replace/Merge candidates. MainForm gathers conflict choices and resolves the candidate against the current published document, then dispatches one revision-checked replace command. `EditorEditingWorkflow` applies it through the same Funscript/ActionHistory path as other edits. Conflicts preview their resolved destination section; boundary actions are preserved. The last conflict resolution and Merge collision preference persist through `EditorSettings`. Insert leaves the tool open; its numeric and selection values persist through `EditorSettings`. A no-op does not mark dirty. Quantitative large-script memory/performance measurement is deferred.

## Undo/Redo

Common `ActionHistory` is owned by `EditorSession` and used by `EditorEditingWorkflow`. Each committed insert, delete, completed drag, or pattern replacement records one delta. Edit > Undo/Redo (Ctrl+Z/Ctrl+Y) dispatch session commands that apply deltas and update logical selection. The title's dirty marker renders published history state; New/Open reset history, and only a successful save marks the persisted checkpoint.

## Future Direction

Keep editing, persistence, and playback ownership distinct. Future player implementations should fit behind `IEditorPlaybackAdapter`; multiple-player UI and additional adapters are not implemented. See the [editor backlog](BACKLOG.md), [shared backlog](../BACKLOG.md), and [GitHub Issues](https://github.com/JamesCase2563/ScriptSyncPilot/issues). Multitrack editing/richer project files are possibilities, not implemented capabilities.
