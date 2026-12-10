using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.HandySync;

/// <summary>
/// Host boundary for Handy connection and setup lifecycle operations.
/// Implementations provide application data and presentation callbacks; the
/// controller owns the client lifecycle and asynchronous work.
/// </summary>
internal interface IHandyConnectionHost
{
    string ConnectionKey { get; }
    AppSettings Settings { get; }
    Funscript? Script { get; }
    long ScriptVersion { get; }
    bool IsClosing { get; }
    CancellationToken LifetimeCancellation { get; }

    HandyApiClient CreateHandyClient(string connectionKey);
    void SetConnectionStatus(string status);
    void SetConnectionControls(bool canConnect, bool canDisconnect);
    void SetHandyReady(bool ready);
    void SetDeviceControlsSupported(bool supported, string stateText);
    void ReportConnectionFailure(string status);
    void Log(string message);
}
