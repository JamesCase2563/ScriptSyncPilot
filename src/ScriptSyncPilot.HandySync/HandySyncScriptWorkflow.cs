using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.HandySync;

/// <summary>Owns script selection and replacement; the session retains all transport resources and gates.</summary>
internal sealed class HandySyncScriptWorkflow(HandySyncSessionController session, Func<string, Funscript> parse)
{
    public Funscript? Script { get; private set; }
    public string Path { get; private set; } = "";
    public long Version { get; private set; }
    public HandySyncWaveformData? Waveform { get; private set; }
    private long _loadGeneration;
    private HandyApiClient? _replacementClient;
    private TaskCompletionSource? _replacement;

    public void SelectScript(Funscript script, string path)
    {
        ArgumentNullException.ThrowIfNull(script);
        var waveform = new HandySyncWaveformData(script.Actions);
        session.CommitScriptState(() =>
        {
            _loadGeneration++;
            Accept(script, path, waveform);
            session.SetPlaybackReady(false);
            return true;
        });
    }

    private void Accept(Funscript script, string path, HandySyncWaveformData waveform)
    {
        Script = script;
        Path = path;
        Version++;
        Waveform = waveform;
    }

    public HandySyncScriptLoadResult? LoadScript(string path)
    {
        var request = session.ReadScriptState(() => session.CanLoadScript ? ++_loadGeneration : 0);
        if (request == 0) return null;
        Funscript script;
        try
        {
            script = parse(path);
            if (script.Actions.Count == 0) throw new InvalidDataException("Funscript contains no actions.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (session.ReadScriptState(() => session.CanLoadScript && request == _loadGeneration))
                session.Log("Could not load script. Check that the file is accessible and contains valid funscript data.");
            return null;
        }

        var waveform = new HandySyncWaveformData(script.Actions);
        TaskCompletionSource? start = null;
        HandyApiClient? client = null;
        var result = session.CommitScriptState(() =>
        {
            if (!session.CanLoadScript || request != _loadGeneration) return null;
            client = session.Handy;
            var replace = client is not null && (session.PlaybackReady || ReferenceEquals(_replacementClient, client) && _replacement is not null);
            var completion = Task.CompletedTask;
            if (replace)
            {
                if (!ReferenceEquals(_replacementClient, client) || _replacement is null)
                {
                    _replacementClient = client;
                    start = _replacement = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                completion = _replacement!.Task;
            }
            Accept(script, path, waveform);
            var selectedVersion = Version;
            session.SetPlaybackReady(false);
            return new HandySyncScriptLoadResult(path, selectedVersion, completion);
        });
        if (result is null) return null;
        try { session.Log($"Loaded funscript with {script.Actions.Count} actions."); }
        finally { if (start is not null) _ = RunReplacementAsync(client!, start); }
        return result;
    }

    public async Task EnsureInstalledAsync(HandyApiClient client, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(session.LifetimeCts.Token, cancellationToken);
        var token = linked.Token;
        await session.DeviceCommandGate.WaitAsync(token);
        try
        {
            while (session.IsCurrentHandyClient(client))
            {
                token.ThrowIfCancellationRequested();
                var selected = session.ReadScriptState(() => (Script, Version));
                if (selected.Script is not { } script) return;
                if (ReferenceEquals(session.InstalledScriptClient, client) && session.InstalledScriptVersion == selected.Version) return;
                if (ReferenceEquals(session.InstalledScriptClient, client)) await client.HsspStopAsync(token);
                if (!session.IsCurrentHandyClient(client)) return;

                session.SetStatus("Uploading script…");
                var url = await client.UploadScriptCsvAsync(script.ToCsv(), token);
                if (!session.IsCurrentHandyClient(client)) return;
                session.Log("Script upload complete; configuring HSSP.");
                token.ThrowIfCancellationRequested();
                if (!IsSelected(script, selected.Version)) continue;

                await client.HsspSetupAsync(url, token);
                token.ThrowIfCancellationRequested();
                if (!session.RecordInstalledScript(client, selected.Version, token)) return;
                session.Log("HSSP setup complete.");
                token.ThrowIfCancellationRequested();
                if (IsSelected(script, selected.Version)) return;
            }
        }
        finally { session.ReleaseDeviceCommandGate(client); }
    }

    private bool IsSelected(Funscript script, long version) => session.ReadScriptState(() => ReferenceEquals(Script, script) && Version == version);

    public async Task<long?> CompletePreparationAsync(HandyApiClient client)
    {
        while (session.CanLoadScript && session.IsCurrentHandyClient(client))
        {
            await EnsureInstalledAsync(client, CancellationToken.None);
            var completed = session.CommitScriptState(() =>
            {
                if (!session.CanLoadScript || !session.IsCurrentHandyClient(client) || Script is null) return -1L;
                // Selection can change after installation releases the gate. Retry instead
                // of leaving a connected client permanently behind the selected revision.
                return session.CompleteDevicePreparation(client) ? Version : 0L;
            });
            if (completed < 0) return null;
            if (completed > 0) return completed;
        }
        return null;
    }

    private async Task RunReplacementAsync(HandyApiClient client, TaskCompletionSource completion)
    {
        try
        {
            while (session.IsCurrentHandyClient(client))
            {
                await EnsureInstalledAsync(client, CancellationToken.None);
                var installed = session.CommitScriptState(() =>
                {
                    if (!session.CanLoadScript || !session.IsCurrentHandyClient(client)) return -1L;
                    if (!ReferenceEquals(session.InstalledScriptClient, client) || session.InstalledScriptVersion != Version) return 0L;
                    var installedVersion = Version;
                    session.SetPlaybackReady(true);
                    return installedVersion;
                });
                if (installed < 0) break;
                if (installed == 0) continue;
                await session.ResumeAfterScriptSetupAsync(client, installed);
                var finished = session.ReadScriptState(() =>
                {
                    if (session.IsCurrentHandyClient(client) && Version != installed) return false;
                    ClearReplacement(completion);
                    return true;
                });
                if (finished) break;
            }
            completion.TrySetResult();
        }
        catch (Exception error) when (error is HandyApiException or IOException or HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            try
            {
                if (session.CanLoadScript && session.IsCurrentHandyClient(client))
                {
                    session.Log($"Could not push new script to device: {error.Message}");
                    await session.DisconnectAfterScriptFailureAsync(client);
                }
                completion.TrySetResult();
            }
            catch (Exception teardownError) { completion.TrySetException(teardownError); }
        }
        catch (Exception error) { completion.TrySetException(error); }
        finally { session.ReadScriptState(() => { ClearReplacement(completion); return true; }); }
    }

    private void ClearReplacement(TaskCompletionSource completion)
    {
        if (!ReferenceEquals(_replacement, completion)) return;
        _replacement = null;
        _replacementClient = null;
    }
}
