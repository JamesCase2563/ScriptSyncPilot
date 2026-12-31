using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

internal sealed class MpvTestPipe : IDisposable
{
    private readonly string _name;
    private readonly NamedPipeServerStream _server;
    private readonly CancellationTokenSource _lifetime = new(TimeSpan.FromSeconds(15));
    private readonly Channel<string> _commands = Channel.CreateUnbounded<string>();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly Task _serverTask;
    private readonly TaskCompletionSource _positionQueryObserved = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Channel<ControlledPositionQuery> _positionQueries = Channel.CreateUnbounded<ControlledPositionQuery>();
    private bool _holdPositionQueries;
    private bool _disposed;

    public MpvTestPipe(string? pipePath = null)
    {
        _name = pipePath is null ? $"ssp-editor-playback-{Guid.NewGuid():N}" : pipePath[(pipePath.LastIndexOf('\\') + 1)..];
        PipePath = $@"\\.\pipe\{_name}";
        _server = new NamedPipeServerStream(_name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        _serverTask = ServeAsync();
    }

    public string PipePath { get; }

    public static string CreatePipePath() => $@"\\.\pipe\ssp-editor-playback-{Guid.NewGuid():N}";

    public Task PositionQueryObserved => _positionQueryObserved.Task;

    public Task<ControlledPositionQuery> WaitForNextPositionQueryAsync(CancellationToken cancellationToken = default) =>
        _positionQueries.Reader.ReadAsync(cancellationToken).AsTask();

    public void HoldPositionQueries() => _holdPositionQueries = true;

    public void Disconnect()
    {
        _lifetime.Cancel();
        _server.Dispose();
    }

    private async Task ServeAsync()
    {
        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                await _server.WaitForConnectionAsync(_lifetime.Token).ConfigureAwait(false);
                using var reader = new StreamReader(_server, Encoding.UTF8, leaveOpen: true);
                while (await reader.ReadLineAsync(_lifetime.Token).ConfigureAwait(false) is { } line)
                {
                    _commands.Writer.TryWrite(line);
                    await RespondToQueryAsync(line).ConfigureAwait(false);
                }
                if (!_lifetime.IsCancellationRequested && _server.IsConnected) _server.Disconnect();
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
        finally
        {
            _commands.Writer.TryComplete();
        }
    }

    private async Task RespondToQueryAsync(string line)
    {
        using var command = JsonDocument.Parse(line);
        var root = command.RootElement;
        if (!root.TryGetProperty("request_id", out var requestId)
            || !root.TryGetProperty("command", out var values)
            || values.GetArrayLength() < 2 || values[0].GetString() != "get_property") return;
        var property = values[1].GetString();
        double value = property == "container-fps" ? 24 : 30;
        ControlledPositionQuery? controlledQuery = null;
        if (property == "time-pos" && _holdPositionQueries)
        {
            controlledQuery = new ControlledPositionQuery();
            await _positionQueries.Writer.WriteAsync(controlledQuery, _lifetime.Token).ConfigureAwait(false);
            _positionQueryObserved.TrySetResult();
            value = await controlledQuery.WaitForResponseAsync(_lifetime.Token).ConfigureAwait(false);
        }
        var response = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            request_id = requestId.GetInt32(), error = "success", data = value
        }) + "\n");
        await _writeGate.WaitAsync(_lifetime.Token).ConfigureAwait(false);
        try
        {
            await _server.WriteAsync(response, _lifetime.Token).ConfigureAwait(false);
            await _server.FlushAsync(_lifetime.Token).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }
        controlledQuery?.MarkResponseWritten();
    }

    internal sealed class ControlledPositionQuery
    {
        private readonly TaskCompletionSource<double> _response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _responseWritten = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ResponseWritten => _responseWritten.Task;

        public void Complete(double position) => _response.TrySetResult(position);

        public Task<double> WaitForResponseAsync(CancellationToken cancellationToken) =>
            _response.Task.WaitAsync(cancellationToken);

        public void MarkResponseWritten() => _responseWritten.TrySetResult();
    }

    public async Task SendPropertyAsync(string property, object value)
    {
        var line = JsonSerializer.Serialize(new { @event = "property-change", name = property, data = value }) + "\n";
        await _writeGate.WaitAsync(_lifetime.Token).ConfigureAwait(false);
        try
        {
            await _server.WriteAsync(Encoding.UTF8.GetBytes(line), _lifetime.Token).ConfigureAwait(false);
            await _server.FlushAsync(_lifetime.Token).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }
    }

    public async Task<string> ReadUntilCommandAsync(string property)
    {
        while (true)
        {
            var line = await _commands.Reader.ReadAsync(_lifetime.Token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(line);
            var command = document.RootElement.GetProperty("command");
            if (command.GetArrayLength() >= 2
                && command[0].GetString() == "set_property"
                && command[1].GetString() == property) return line;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _server.Dispose();
        try { _serverTask.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
        _writeGate.Dispose();
        _lifetime.Dispose();
    }
}
