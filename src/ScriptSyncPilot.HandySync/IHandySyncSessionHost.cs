namespace ScriptSyncPilot.HandySync;

/// <summary>
/// Composition settings and safe logging; lifecycle and dispatch belong to the session.
/// Accepted values, preferences, status and value health commit in the session;
/// presentation receives immutable snapshots through IHandySyncSessionView.
/// </summary>
internal interface IHandySyncSessionHost
{
    AppSettings Settings { get; }
    void Log(string message);
}
