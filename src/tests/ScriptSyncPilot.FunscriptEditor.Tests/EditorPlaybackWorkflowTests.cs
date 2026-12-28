using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.Common;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class EditorPlaybackWorkflowTests
{
    [TestMethod]
    public async Task LaunchUsesPausedOneXDefaultsAndOnlyTerminatesItsOwnedProcess()
    {
        using var host = new RecordingPlaybackProcessHost();
        using var workflow = new EditorPlaybackWorkflow(static () => new MpvSession(), host);
        const string pipe = @"\\.\pipe\editor-playback-owned-test";

        await workflow.LaunchAsync("mpv-test.exe", "movie file.mkv", pipe);

        var process = host.Started.Single();
        CollectionAssert.AreEqual(new[]
        {
            $"--input-ipc-server={pipe}", "--pause", "--speed=1", "movie file.mkv"
        }, process.Arguments.ToArray());
        Assert.IsTrue(workflow.IsConnected);
        Assert.IsTrue(workflow.IsPaused);

        workflow.Detach();
        Assert.AreEqual(0, process.Terminations, "Detaching must leave an editor-launched player alive.");
        Assert.IsTrue(process.IsRunning);

        await workflow.AttachAsync(pipe);
        Assert.AreEqual(0, process.Terminations, "Reattaching to the owned pipe must preserve its process.");

        workflow.Shutdown();
        Assert.AreEqual(1, process.Terminations, "Shutdown must terminate the process launched by this workflow.");
        Assert.IsFalse(process.IsRunning);
        workflow.Shutdown();
        Assert.AreEqual(1, process.Terminations, "Repeated shutdown must not terminate the process more than once.");
    }

    [TestMethod]
    public async Task ExternalPlayerIsNeverTerminatedByDetachOrShutdown()
    {
        using var host = new RecordingPlaybackProcessHost();
        using var workflow = new EditorPlaybackWorkflow(static () => new MpvSession(), host);
        using var external = new TestPipe();

        await workflow.AttachAsync(external.PipePath);
        workflow.Detach();
        await workflow.AttachAsync(external.PipePath);
        workflow.Shutdown();

        Assert.AreEqual(0, host.TerminationCount);
        Assert.AreEqual(0, host.Started.Count);
    }

    [TestMethod]
    public async Task ReplacingOwnedPlayerWithExternalPipeTerminatesOnlyTheOwnedProcess()
    {
        using var host = new RecordingPlaybackProcessHost();
        using var workflow = new EditorPlaybackWorkflow(static () => new MpvSession(), host);
        using var external = new TestPipe();
        const string ownedPipe = @"\\.\pipe\editor-playback-replacement-test";

        await workflow.LaunchAsync("mpv-test.exe", "movie.mkv", ownedPipe);
        var ownedProcess = host.Started.Single();
        await workflow.AttachAsync(external.PipePath);

        Assert.AreEqual(1, ownedProcess.Terminations);
        Assert.IsTrue(workflow.IsConnected);
        workflow.Shutdown();
        Assert.AreEqual(1, ownedProcess.Terminations,
            "Shutting down after external attach must not terminate anything a second time.");
    }

    [TestMethod]
    public async Task ObservationsPublishAndCallbacksFromReplacedPlayerAreIgnored()
    {
        using var host = new RecordingPlaybackProcessHost();
        using var workflow = new EditorPlaybackWorkflow(static () => new MpvSession(), host);
        using var oldPipe = new TestPipe();
        using var currentPipe = new TestPipe();

        await workflow.AttachAsync(oldPipe.PipePath);
        var oldSession = workflow.Session!;
        await oldPipe.SendPropertyAsync("time-pos", 12.5);
        await oldPipe.SendPropertyAsync("pause", false);
        await oldPipe.SendPropertyAsync("duration", 180.0);
        await oldPipe.SendPropertyAsync("speed", 1.5);
        await oldPipe.SendPropertyAsync("estimated-vf-fps", 29.97);
        await WaitUntilAsync(() => workflow.PositionSeconds == 12.5
            && !workflow.IsPaused && workflow.DurationSeconds == 180
            && workflow.Speed == 1.5 && workflow.FrameRate == 29.97);

        await workflow.AttachAsync(currentPipe.PipePath);
        var currentSession = workflow.Session;
        await currentPipe.SendPropertyAsync("time-pos", 42.0);
        await currentPipe.SendPropertyAsync("pause", false);
        await currentPipe.SendPropertyAsync("duration", 240.0);
        await currentPipe.SendPropertyAsync("speed", 2.0);
        await currentPipe.SendPropertyAsync("estimated-vf-fps", 24.0);
        await WaitUntilAsync(() => workflow.PositionSeconds == 42
            && !workflow.IsPaused && workflow.DurationSeconds == 240
            && workflow.Speed == 2 && workflow.FrameRate == 24);

        Observe(oldSession, "time-pos", "99");
        Observe(oldSession, "pause", "true");
        Observe(oldSession, "duration", "999");
        Observe(oldSession, "speed", "4");
        Observe(oldSession, "estimated-vf-fps", "60");

        Assert.AreSame(currentSession, workflow.Session);
        Assert.AreEqual(42, workflow.PositionSeconds);
        Assert.IsFalse(workflow.IsPaused);
        Assert.AreEqual(240, workflow.DurationSeconds);
        Assert.AreEqual(2, workflow.Speed);
        Assert.AreEqual(24, workflow.FrameRate);
    }

    [TestMethod]
    public async Task DirectionAndQueuedKeyboardSpeedAreWrittenInOrder()
    {
        using var host = new RecordingPlaybackProcessHost();
        using var workflow = new EditorPlaybackWorkflow(static () => new MpvSession(), host);
        using var pipe = new TestPipe();

        await workflow.AttachAsync(pipe.PipePath);
        await WaitUntilAsync(() => workflow.FrameRate == 30);
        workflow.Execute(new SetDirectionAndQueueSpeedCommand(false, 1.25m, workflow.Generation));

        var direction = await pipe.ReadUntilCommandAsync("play-direction");
        var speed = await pipe.ReadUntilCommandAsync("speed");
        AssertCommand(direction, "set_property", "play-direction", "backward");
        AssertCommand(speed, "set_property", "speed", 1.25);
    }

    private static void AssertCommand(string line, string name, string property, object value)
    {
        using var document = JsonDocument.Parse(line);
        var command = document.RootElement.GetProperty("command");
        Assert.AreEqual(name, command[0].GetString());
        Assert.AreEqual(property, command[1].GetString());
        if (value is string text) Assert.AreEqual(text, command[2].GetString());
        else Assert.AreEqual(Convert.ToDouble(value), command[2].GetDouble());
    }

    private static void Observe(MpvSession session, string property, string value) =>
        typeof(MpvSession).GetMethod("HandleLine", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(session, [$"{{\"event\":\"property-change\",\"name\":\"{property}\",\"data\":{value}}}"]);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(5, timeout.Token);
    }

    private sealed class RecordingPlaybackProcessHost : IPlaybackProcessHost, IDisposable
    {
        public sealed class StartedProcess(string executable, IReadOnlyList<string> arguments, TestPipe pipe)
        {
            public string Executable { get; } = executable;
            public IReadOnlyList<string> Arguments { get; } = arguments;
            public TestPipe Pipe { get; } = pipe;
            public bool IsRunning { get; set; } = true;
            public int Terminations { get; set; }
        }

        private readonly List<TestPipe> _pipes = [];
        public List<StartedProcess> Started { get; } = [];
        public int TerminationCount => Started.Sum(process => process.Terminations);

        public object Start(string executable, IReadOnlyList<string> arguments)
        {
            var pipeArgument = arguments.Single(argument => argument.StartsWith("--input-ipc-server=", StringComparison.Ordinal));
            var pipe = new TestPipe(pipeArgument["--input-ipc-server=".Length..]);
            _pipes.Add(pipe);
            var process = new StartedProcess(executable, arguments.ToArray(), pipe);
            Started.Add(process);
            return process;
        }

        public bool IsRunning(object process) => process is StartedProcess { IsRunning: true };

        public void Terminate(object process)
        {
            if (process is not StartedProcess started || !started.IsRunning) return;
            started.Terminations++;
            started.IsRunning = false;
        }

        public void Dispose()
        {
            foreach (var pipe in _pipes) pipe.Dispose();
        }
    }

    private sealed class TestPipe : IDisposable
    {
        private readonly string _name;
        private readonly NamedPipeServerStream _server;
        private readonly CancellationTokenSource _lifetime = new(TimeSpan.FromSeconds(15));
        private readonly Channel<string> _commands = Channel.CreateUnbounded<string>();
        private readonly SemaphoreSlim _writeGate = new(1, 1);
        private readonly Task _serverTask;
        private bool _disposed;

        public TestPipe(string? pipePath = null)
        {
            _name = pipePath is null ? $"ssp-editor-playback-{Guid.NewGuid():N}" : pipePath[(pipePath.LastIndexOf('\\') + 1)..];
            PipePath = $@"\\.\pipe\{_name}";
            _server = new NamedPipeServerStream(_name, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            _serverTask = ServeAsync();
        }

        public string PipePath { get; }
        private async Task ServeAsync()
        {
            try
            {
                while (!_lifetime.IsCancellationRequested)
                {
                    await _server.WaitForConnectionAsync(_lifetime.Token);
                    using var reader = new StreamReader(_server, Encoding.UTF8, leaveOpen: true);
                    while (await reader.ReadLineAsync(_lifetime.Token) is { } line)
                    {
                        _commands.Writer.TryWrite(line);
                        await RespondToQueryAsync(line);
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
            var value = property == "container-fps" ? 24 : 30;
            var response = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                request_id = requestId.GetInt32(), error = "success", data = value
            }) + "\n");
            await _writeGate.WaitAsync(_lifetime.Token);
            try
            {
                await _server.WriteAsync(response, _lifetime.Token);
                await _server.FlushAsync(_lifetime.Token);
            }
            finally { _writeGate.Release(); }
        }

        public async Task SendPropertyAsync(string property, object value)
        {
            var line = JsonSerializer.Serialize(new { @event = "property-change", name = property, data = value }) + "\n";
            await _writeGate.WaitAsync(_lifetime.Token);
            try
            {
                await _server.WriteAsync(Encoding.UTF8.GetBytes(line), _lifetime.Token);
                await _server.FlushAsync(_lifetime.Token);
            }
            finally { _writeGate.Release(); }
        }

        public async Task<string> ReadUntilCommandAsync(string property)
        {
            while (true)
            {
                var line = await _commands.Reader.ReadAsync(_lifetime.Token);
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
}
