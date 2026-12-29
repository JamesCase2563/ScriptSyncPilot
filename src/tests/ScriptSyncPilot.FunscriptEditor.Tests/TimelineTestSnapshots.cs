using ScriptSyncPilot.Common;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

internal static class TimelineTestSnapshots
{
    private static long _revision;

    public static void Render(EditorSession session, TimelineControl timeline) =>
        timeline.RenderState(session.State);

    public static void Render(TimelineControl timeline, Funscript script)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        ArgumentNullException.ThrowIfNull(script);
        var revision = Interlocked.Increment(ref _revision);
        var state = new EditorSessionState(
            Revision: revision,
            Document: new EditorDocumentState(Guid.NewGuid(), revision, null,
                Array.AsReadOnly(script.Actions.ToArray())),
            SelectionHistory: new EditorSelectionHistoryState(null, false, false, false),
            Playback: new EditorPlaybackState(0, false, true, 0, 0, null, null, null, null,
                false, true, true),
            Commands: new EditorCommandAvailabilityState(false, false, false, false, false, false));
        timeline.RenderState(state);
    }
}
