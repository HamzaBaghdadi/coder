using System.Text.Json;
using System.Text.Json.Nodes;
using Coder.Core.Lsp;

namespace Coder.Core.Debugging;

public enum DebugState
{
    Starting,
    Running,
    Stopped,
    Ended,
}

/// <summary>
/// One debug session: a debug adapter process and the program it debugs. Follows the Debug Adapter Protocol's
/// startup (<c>initialize</c>, <c>launch</c>, then on <c>initialized</c> the breakpoints and
/// <c>configurationDone</c>) and exposes stepping, the stack, variables and evaluation. Events come on the
/// connection's reading thread; the caller moves them to the UI.
/// </summary>
public sealed class DebugSession : IAsyncDisposable
{
    private readonly DebugAdapterDefinition _adapter;
    private readonly LaunchConfiguration _launch;
    private readonly Func<IReadOnlyDictionary<string, IReadOnlyList<SourceBreakpoint>>> _breakpoints;
    private readonly string _workingDirectory;
    private readonly TaskCompletionSource _configured = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ProcessTransport? _transport;
    private DapConnection? _connection;
    private JsonElement _capabilities;
    private DebugState _state = DebugState.Starting;

    /// <param name="breakpoints">Every breakpoint, by file, when the adapter is ready for them.</param>
    public DebugSession(DebugAdapterDefinition adapter, LaunchConfiguration launch, string workingDirectory, Func<IReadOnlyDictionary<string, IReadOnlyList<SourceBreakpoint>>> breakpoints)
    {
        _adapter = adapter;
        _launch = launch;
        _workingDirectory = workingDirectory;
        _breakpoints = breakpoints;
    }

    public string Name => _launch.Name;

    public DebugState State => _state;

    /// <summary>Program output and the adapter's messages: category (<c>stdout</c>, <c>stderr</c>, <c>console</c>) and text.</summary>
    public event Action<string, string>? Output;

    public event Action<DebugStop>? Stopped;

    public event Action? Continued;

    /// <summary>The session ended; the program's exit code when known.</summary>
    public event Action<int?>? Ended;

    /// <summary>Breakpoints the adapter confirmed (or moved) for a file.</summary>
    public event Action<string, IReadOnlyList<VerifiedBreakpoint>>? BreakpointsVerified;

    public IReadOnlyList<ExceptionFilter> ExceptionFilters { get; private set; } = [];

    /// <summary>The program's exit code, once it exited.</summary>
    public int? ExitCode { get; private set; }

    /// <summary>
    /// Starts the adapter and the program. Completes once the launch is answered: the program runs (or stopped at
    /// a breakpoint). Throws <see cref="DebugAdapterException"/> with the adapter's reason when it can't start.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _transport = ProcessTransport.Start(_adapter.Program, _adapter.Arguments, _workingDirectory, _adapter.Environment);
        _connection = new DapConnection(_transport.Input, _transport.Output);
        _connection.EventReceived += OnEvent;
        _connection.Closed += error =>
        {
            if (_state != DebugState.Ended)
            {
                if (error is not null || _transport?.RecentErrorOutput is { Length: > 0 })
                {
                    Output?.Invoke("stderr", $"The debug adapter stopped. {_transport?.RecentErrorOutput}\n");
                }

                End();
            }
        };
        _connection.ReverseRequest = (command, _) => Task.FromResult<JsonNode?>(null);
        _connection.Start();

        _capabilities = await _connection.RequestAsync("initialize", new JsonObject
        {
            ["clientID"] = "coder",
            ["clientName"] = "Semi Coder",
            ["adapterID"] = _adapter.Type,
            ["locale"] = "en",
            ["linesStartAt1"] = true,
            ["columnsStartAt1"] = true,
            ["pathFormat"] = "path",
            ["supportsVariableType"] = true,
            ["supportsVariablePaging"] = false,
            ["supportsRunInTerminalRequest"] = false,
            ["supportsProgressReporting"] = false,
        }, cancellationToken).ConfigureAwait(false);
        ExceptionFilters = _capabilities.ValueKind == JsonValueKind.Object && _capabilities.TryGetProperty("exceptionBreakpointFilters", out var filters) && filters.ValueKind == JsonValueKind.Array
            ? filters.EnumerateArray().Select(f => new ExceptionFilter(
                f.TryGetProperty("filter", out var id) ? id.GetString() ?? string.Empty : string.Empty,
                f.TryGetProperty("label", out var label) ? label.GetString() ?? string.Empty : string.Empty,
                f.TryGetProperty("default", out var d) && d.ValueKind == JsonValueKind.True)).Where(f => f.Id.Length > 0).ToList()
            : [];

        // The launch is answered after configurationDone by some adapters, before it by others: send it, then
        // configure when the adapter says it's ready (initialized), and wait for both.
        var launch = _connection.RequestAsync(_launch.Request, _launch.Arguments.DeepClone(), cancellationToken);
        var ready = await Task.WhenAny(launch, _configured.Task).ConfigureAwait(false);
        if (ready == launch)
        {
            await launch.ConfigureAwait(false); // a failed launch throws here, with the adapter's reason
            await _configured.Task.WaitAsync(TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await launch.ConfigureAwait(false);
        }

        if (_state == DebugState.Starting)
        {
            _state = DebugState.Running;
        }
    }

    private void OnEvent(string name, JsonElement body)
    {
        switch (name)
        {
            case "initialized":
                _ = ConfigureAsync();
                break;
            case "output":
                var category = Text(body, "category") ?? "console";
                if (category != "telemetry" && Text(body, "output") is { } text)
                {
                    Output?.Invoke(category, text);
                }

                break;
            case "stopped":
                _state = DebugState.Stopped;
                Stopped?.Invoke(new DebugStop(
                    Text(body, "reason") ?? "pause",
                    body.ValueKind == JsonValueKind.Object && body.TryGetProperty("threadId", out var thread) && thread.TryGetInt32(out var id) ? id : null,
                    Text(body, "description"),
                    Text(body, "text")));
                break;
            case "continued":
                _state = DebugState.Running;
                Continued?.Invoke();
                break;
            case "exited":
                ExitCode = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("exitCode", out var code) && code.TryGetInt32(out var exit) ? exit : null;
                break;
            case "terminated":
                End();
                break;
        }
    }

    /// <summary>The adapter is ready: every breakpoint, the default exception filters, then configurationDone.</summary>
    private async Task ConfigureAsync()
    {
        try
        {
            foreach (var (path, list) in _breakpoints())
            {
                await SetBreakpointsAsync(path, list).ConfigureAwait(false);
            }

            if (ExceptionFilters.Count > 0)
            {
                await _connection!.RequestAsync("setExceptionBreakpoints", new JsonObject
                {
                    ["filters"] = new JsonArray(ExceptionFilters.Where(f => f.Default).Select(f => (JsonNode)f.Id).ToArray()),
                }).ConfigureAwait(false);
            }

            if (_capabilities.ValueKind == JsonValueKind.Object && _capabilities.TryGetProperty("supportsConfigurationDoneRequest", out var done) && done.ValueKind == JsonValueKind.True)
            {
                await _connection!.RequestAsync("configurationDone", null).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is DebugAdapterException or IOException)
        {
            Output?.Invoke("stderr", $"Couldn't set breakpoints: {exception.Message}\n");
        }
        finally
        {
            _configured.TrySetResult();
        }
    }

    /// <summary>Sends a file's breakpoints (all of them: the protocol replaces the file's list).</summary>
    public async Task SetBreakpointsAsync(string path, IReadOnlyList<SourceBreakpoint> breakpoints)
    {
        if (_connection is not { IsClosed: false })
        {
            return;
        }

        var enabled = breakpoints.Where(b => b.Enabled).OrderBy(b => b.Line).ToList();
        var list = new JsonArray();
        foreach (var breakpoint in enabled)
        {
            var item = new JsonObject { ["line"] = breakpoint.Line + 1 };
            if (breakpoint.Condition is { Length: > 0 } condition)
            {
                item["condition"] = condition;
            }

            list.Add((JsonNode)item);
        }

        try
        {
            var body = await _connection.RequestAsync("setBreakpoints", new JsonObject
            {
                ["source"] = new JsonObject { ["path"] = path, ["name"] = Path.GetFileName(path) },
                ["breakpoints"] = list,
                ["lines"] = new JsonArray(enabled.Select(b => (JsonNode)(b.Line + 1)).ToArray()),
            }).ConfigureAwait(false);
            if (body.TryGetProperty("breakpoints", out var verified) && verified.ValueKind == JsonValueKind.Array)
            {
                BreakpointsVerified?.Invoke(path, verified.EnumerateArray().Select((v, i) => new VerifiedBreakpoint(
                    v.TryGetProperty("line", out var line) && line.TryGetInt32(out var l) ? l - 1 : enabled[Math.Min(i, enabled.Count - 1)].Line,
                    v.TryGetProperty("verified", out var ok) && ok.ValueKind == JsonValueKind.True,
                    Text(v, "message"))).ToList());
            }
        }
        catch (Exception exception) when (exception is DebugAdapterException or IOException)
        {
            Output?.Invoke("stderr", $"Couldn't set breakpoints in {Path.GetFileName(path)}: {exception.Message}\n");
        }
    }

    // Execution -------------------------------------------------------------------------------------------------

    public Task ContinueAsync(int threadId) => StepAsync("continue", threadId);

    public Task StepOverAsync(int threadId) => StepAsync("next", threadId);

    public Task StepIntoAsync(int threadId) => StepAsync("stepIn", threadId);

    public Task StepOutAsync(int threadId) => StepAsync("stepOut", threadId);

    public async Task PauseAsync(int threadId) => await Request("pause", new JsonObject { ["threadId"] = threadId }).ConfigureAwait(false);

    private async Task StepAsync(string command, int threadId)
    {
        _state = DebugState.Running;
        Continued?.Invoke(); // the protocol doesn't always send "continued" after a step: the UI clears the stop now
        await Request(command, new JsonObject { ["threadId"] = threadId }).ConfigureAwait(false);
    }

    /// <summary>Ends the session: the program is stopped too (it was launched for debugging).</summary>
    public async Task StopAsync()
    {
        if (_connection is { IsClosed: false } connection)
        {
            try
            {
                await connection.RequestAsync("disconnect", new JsonObject { ["terminateDebuggee"] = true, ["restart"] = false })
                    .WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is DebugAdapterException or IOException or TimeoutException)
            {
            }
        }

        End();
    }

    // Inspecting ------------------------------------------------------------------------------------------------

    public async Task<IReadOnlyList<DebugThread>> ThreadsAsync()
    {
        var body = await Request("threads", null).ConfigureAwait(false);
        return body.TryGetProperty("threads", out var threads) && threads.ValueKind == JsonValueKind.Array
            ? threads.EnumerateArray().Select(t => new DebugThread(t.GetProperty("id").GetInt32(), Text(t, "name") ?? $"Thread {t.GetProperty("id").GetInt32()}")).ToList()
            : [];
    }

    public async Task<IReadOnlyList<DebugStackFrame>> StackTraceAsync(int threadId)
    {
        var body = await Request("stackTrace", new JsonObject { ["threadId"] = threadId, ["startFrame"] = 0, ["levels"] = 200 }).ConfigureAwait(false);
        return body.TryGetProperty("stackFrames", out var frames) && frames.ValueKind == JsonValueKind.Array
            ? frames.EnumerateArray().Select(f => new DebugStackFrame(
                f.GetProperty("id").GetInt32(),
                Text(f, "name") ?? "?",
                f.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.Object ? Text(source, "path") : null,
                f.TryGetProperty("line", out var line) && line.TryGetInt32(out var l) ? Math.Max(0, l - 1) : 0,
                f.TryGetProperty("column", out var column) && column.TryGetInt32(out var c) ? Math.Max(0, c - 1) : 0)).ToList()
            : [];
    }

    public async Task<IReadOnlyList<DebugScope>> ScopesAsync(int frameId)
    {
        var body = await Request("scopes", new JsonObject { ["frameId"] = frameId }).ConfigureAwait(false);
        return body.TryGetProperty("scopes", out var scopes) && scopes.ValueKind == JsonValueKind.Array
            ? scopes.EnumerateArray().Select(s => new DebugScope(
                Text(s, "name") ?? "Scope",
                s.TryGetProperty("variablesReference", out var r) && r.TryGetInt32(out var reference) ? reference : 0,
                s.TryGetProperty("expensive", out var e) && e.ValueKind == JsonValueKind.True)).ToList()
            : [];
    }

    public async Task<IReadOnlyList<DebugVariable>> VariablesAsync(int reference)
    {
        var body = await Request("variables", new JsonObject { ["variablesReference"] = reference }).ConfigureAwait(false);
        return body.TryGetProperty("variables", out var variables) && variables.ValueKind == JsonValueKind.Array
            ? variables.EnumerateArray().Select(v => new DebugVariable(
                Text(v, "name") ?? "?",
                Text(v, "value") ?? string.Empty,
                Text(v, "type"),
                v.TryGetProperty("variablesReference", out var r) && r.TryGetInt32(out var child) ? child : 0,
                Text(v, "evaluateName"))).ToList()
            : [];
    }

    /// <summary>Evaluates an expression in a frame: <paramref name="context"/> is <c>repl</c> (the console), <c>watch</c> or <c>hover</c>.</summary>
    public async Task<DebugVariable> EvaluateAsync(string expression, int? frameId, string context)
    {
        var arguments = new JsonObject { ["expression"] = expression, ["context"] = context };
        if (frameId is { } frame)
        {
            arguments["frameId"] = frame;
        }

        var body = await Request("evaluate", arguments).ConfigureAwait(false);
        return new DebugVariable(expression, Text(body, "result") ?? string.Empty, Text(body, "type"),
            body.TryGetProperty("variablesReference", out var r) && r.TryGetInt32(out var reference) ? reference : 0, expression);
    }

    private Task<JsonElement> Request(string command, JsonNode? arguments) =>
        _connection is { IsClosed: false } connection
            ? connection.RequestAsync(command, arguments)
            : Task.FromException<JsonElement>(new DebugAdapterException("The debug session has ended."));

    private void End()
    {
        if (_state == DebugState.Ended)
        {
            return;
        }

        _state = DebugState.Ended;
        _configured.TrySetResult();
        Ended?.Invoke(ExitCode);
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public async ValueTask DisposeAsync()
    {
        if (_state != DebugState.Ended)
        {
            await StopAsync().ConfigureAwait(false);
        }

        _connection?.Dispose();
        _transport?.Dispose();
    }
}
