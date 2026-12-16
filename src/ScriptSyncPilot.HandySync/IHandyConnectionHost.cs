using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.HandySync;

/// <summary>
/// Host boundary for Handy connection and setup lifecycle operations.
/// Implementations provide lifecycle inputs, client creation and safe logging.
/// Connection state and status are published only through the session snapshot.
/// </summary>
internal interface IHandyConnectionHost
{
    AppSettings Settings { get; }
    bool IsClosing { get; }
    CancellationToken LifetimeCancellation { get; }

    HandyApiClient CreateHandyClient(string connectionKey);
    void Log(string message);
}
