using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.HandySync;

/// <summary>
/// Application inputs and safe logging retained during workflow extraction.
/// Accepted values, preferences, status and value health commit in the session;
/// presentation receives immutable snapshots through IHandySyncSessionView.
/// </summary>
internal interface IHandySyncSessionHost
{
    AppSettings Settings { get; }
    Funscript? Script { get; }
    bool IsClosing { get; }
    CancellationToken LifetimeCancellation { get; }

    void Post(Action callback);
    void Log(string message);
}
