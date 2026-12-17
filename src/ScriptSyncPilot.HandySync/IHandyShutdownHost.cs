namespace ScriptSyncPilot.HandySync;

/// <summary>
/// Diagnostic callbacks used while the session controller coordinates application shutdown.
/// The host supplies user-visible reporting; the controller owns
/// cancellation, transition draining, client teardown, and resource disposal.
/// </summary>
internal interface IHandyShutdownHost
{
    void SetShutdownPendingState();
    void ReportShutdownFailure(Exception error);
}

internal readonly record struct HandySyncShutdownResult(
    bool Completed,
    bool TimedOut,
    bool AlreadyRequested);
