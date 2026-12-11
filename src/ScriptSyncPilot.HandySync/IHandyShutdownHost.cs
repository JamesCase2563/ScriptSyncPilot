namespace ScriptSyncPilot.HandySync;

/// <summary>
/// Host callbacks used while the session controller coordinates application shutdown.
/// The host owns form-close policy and user-visible reporting; the controller owns
/// cancellation, transition draining, client teardown, and resource disposal.
/// </summary>
internal interface IHandyShutdownHost
{
    bool IsShutdownRequested { get; }
    void SetShutdownStartedState();
    void SetShutdownPendingState();
    void ReportShutdownFailure(Exception error);
    void SetShutdownCompletedState();
}

internal readonly record struct HandySyncShutdownResult(
    bool Completed,
    bool TimedOut,
    bool AlreadyRequested);
