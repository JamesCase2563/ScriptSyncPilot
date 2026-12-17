namespace ScriptSyncPilot.HandySync;

/// <summary>Coordinates connection and its failure cleanup using the session's shared resources.</summary>
internal sealed class HandySyncConnectionWorkflow(
    HandySyncSessionController session, IHandyConnectionHost host, IHandyDevicePollHost controls)
{
    public async Task<bool> ConnectAsync(string connectionKey)
    {
        HandyApiClient? connectingClient = null;
        var initialGeneration = session.HandyGeneration;
        bool IsCurrentAttempt() => !session.IsClosing && !session.LifetimeCts.IsCancellationRequested
            && !session.HandyDisconnecting && (connectingClient is not null
                ? session.IsCurrentHandyClient(connectingClient)
                : session.Handy is null && session.HandyGeneration == initialGeneration);
        bool RetainFailureStatus(string status) => session.RetainDisconnectFailureStatus(connectingClient,
            connectingClient is null ? initialGeneration : session.HandyGeneration, status) && IsCurrentAttempt();
        try
        {
            session.SetStatus("Connecting to Handy…");
            if (!session.TryCreateHandyClient(host, connectionKey, out var client) || client is null) return false;
            connectingClient = client;
            var failure = await session.PrepareDeviceAsync(host, controls, client);
            if (!IsCurrentAttempt()) return false;
            if (failure is not null)
            {
                if (!RetainFailureStatus(failure)) return false;
                await session.DisconnectHandyAsync();
                return false;
            }
            var installedVersion = await session.CompleteDevicePreparationAsync(client);
            if (installedVersion is not { } version || !IsCurrentAttempt()) return false;
            await session.ResumeAfterScriptSetupAsync(client, version);
            return session.IsCurrentHandyClient(client);
        }
        catch (Exception error) when (error is HandyApiException or IOException or HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            if (!IsCurrentAttempt()) return false;
            var status = session.ReportConnectionFailure(host, error);
            // Safe logging may invoke an observer. Do not tear down a connection
            // that became current while the original failure was being reported.
            if (!IsCurrentAttempt()) return false;
            if (!RetainFailureStatus(status)) return false;
            await session.DisconnectHandyAsync();
            return false;
        }
    }
}
