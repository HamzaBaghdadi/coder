using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Coder.Core.Lsp;

namespace Coder.Core.Debugging;

/// <summary>A failed Debug Adapter Protocol request: the adapter's message (shown to the user).</summary>
public sealed class DebugAdapterException(string message) : Exception(message);

/// <summary>
/// The Debug Adapter Protocol on a pair of streams (an adapter's stdio): <c>Content-Length</c> framed JSON, like LSP,
/// but with <c>seq</c>-numbered requests, responses matched by <c>request_seq</c>, and events.
/// </summary>
public sealed class DapConnection : IDisposable
{
    private readonly Stream _output;
    private readonly JsonRpcConnection.FrameReader _reader;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private int _seq;
    private int _closed;

    public DapConnection(Stream input, Stream output)
    {
        _output = output;
        _reader = new JsonRpcConnection.FrameReader(input);
    }

    /// <summary>An event: its name and body (raised on the reading thread).</summary>
    public event Action<string, JsonElement>? EventReceived;

    /// <summary>The adapter asks something of Coder (<c>runInTerminal</c>, <c>startDebugging</c>); null answers "not supported".</summary>
    public Func<string, JsonElement, Task<JsonNode?>>? ReverseRequest { get; set; }

    /// <summary>The adapter went away (or broke the protocol); null for a clean end.</summary>
    public event Action<Exception?>? Closed;

    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    public void Start() => _ = Task.Run(ReadLoopAsync);

    /// <summary>Sends a request; returns the response's <c>body</c> (an empty object when it has none).</summary>
    /// <exception cref="DebugAdapterException">The adapter answered with <c>success: false</c>.</exception>
    public async Task<JsonElement> RequestAsync(string command, JsonNode? arguments, CancellationToken cancellationToken = default)
    {
        var seq = Interlocked.Increment(ref _seq);
        var waiting = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[seq] = waiting;
        var message = new JsonObject { ["seq"] = seq, ["type"] = "request", ["command"] = command };
        if (arguments is not null)
        {
            message["arguments"] = arguments;
        }

        try
        {
            await WriteAsync(message).ConfigureAwait(false);
        }
        catch
        {
            _pending.TryRemove(seq, out _);
            throw;
        }

        await using var registration = cancellationToken.Register(() =>
        {
            if (_pending.TryRemove(seq, out var cancelled))
            {
                cancelled.TrySetCanceled(cancellationToken);
            }
        }).ConfigureAwait(false);
        return await waiting.Task.ConfigureAwait(false);
    }

    private async Task WriteAsync(JsonObject message)
    {
        if (IsClosed)
        {
            throw new IOException("The debug adapter has stopped.");
        }

        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length.ToString(CultureInfo.InvariantCulture)}\r\n\r\n");
        await _writeLock.WaitAsync(_lifetime.Token).ConfigureAwait(false);
        try
        {
            await _output.WriteAsync(header, _lifetime.Token).ConfigureAwait(false);
            await _output.WriteAsync(body, _lifetime.Token).ConfigureAwait(false);
            await _output.FlushAsync(_lifetime.Token).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        Exception? error = null;
        try
        {
            while (await _reader.ReadAsync(_lifetime.Token).ConfigureAwait(false) is { } body)
            {
                using var document = JsonDocument.Parse(body);
                Dispatch(document.RootElement.Clone());
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is IOException or JsonException or FormatException or ObjectDisposedException)
        {
            error = exception;
        }

        Close(error);
    }

    private void Dispatch(JsonElement message)
    {
        var type = message.TryGetProperty("type", out var t) ? t.GetString() : null;
        switch (type)
        {
            case "response":
                if (message.TryGetProperty("request_seq", out var requestSeq) && requestSeq.TryGetInt32(out var seq) && _pending.TryRemove(seq, out var waiting))
                {
                    var success = message.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
                    if (success)
                    {
                        waiting.TrySetResult(message.TryGetProperty("body", out var body) ? body : JsonDocument.Parse("{}").RootElement.Clone());
                    }
                    else
                    {
                        waiting.TrySetException(new DebugAdapterException(ErrorText(message)));
                    }
                }

                break;
            case "event":
                var name = message.TryGetProperty("event", out var e) ? e.GetString() ?? string.Empty : string.Empty;
                EventReceived?.Invoke(name, message.TryGetProperty("body", out var eventBody) ? eventBody : default);
                break;
            case "request":
                _ = AnswerAsync(message);
                break;
        }
    }

    /// <summary>A failure's message: the formatted <c>body.error</c> when there is one, else <c>message</c>.</summary>
    private static string ErrorText(JsonElement message)
    {
        if (message.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Object && body.TryGetProperty("error", out var error)
            && error.TryGetProperty("format", out var format) && format.GetString() is { Length: > 0 } text)
        {
            if (error.TryGetProperty("variables", out var variables) && variables.ValueKind == JsonValueKind.Object)
            {
                foreach (var variable in variables.EnumerateObject())
                {
                    text = text.Replace("{" + variable.Name + "}", variable.Value.ToString(), StringComparison.Ordinal);
                }
            }

            return text;
        }

        return message.TryGetProperty("message", out var m) && m.GetString() is { Length: > 0 } plain ? plain : "The debug adapter reported an error.";
    }

    private async Task AnswerAsync(JsonElement request)
    {
        var command = request.TryGetProperty("command", out var c) ? c.GetString() ?? string.Empty : string.Empty;
        var arguments = request.TryGetProperty("arguments", out var a) ? a : default;
        JsonNode? body = null;
        var success = false;
        string? message = null;
        try
        {
            if (ReverseRequest is { } handler)
            {
                body = await handler(command, arguments).ConfigureAwait(false);
                success = body is not null;
            }

            message = success ? null : $"Semi Coder doesn't support {command}.";
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or DebugAdapterException)
        {
            message = exception.Message;
        }

        try
        {
            var response = new JsonObject
            {
                ["seq"] = Interlocked.Increment(ref _seq),
                ["type"] = "response",
                ["request_seq"] = request.TryGetProperty("seq", out var seq) ? JsonNode.Parse(seq.GetRawText()) : 0,
                ["command"] = command,
                ["success"] = success,
            };
            if (body is not null)
            {
                response["body"] = body;
            }

            if (message is not null)
            {
                response["message"] = message;
            }

            await WriteAsync(response).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private void Close(Exception? error)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        foreach (var seq in _pending.Keys)
        {
            if (_pending.TryRemove(seq, out var waiting))
            {
                waiting.TrySetException(new IOException("The debug adapter has stopped."));
            }
        }

        Closed?.Invoke(error);
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        Close(null);
    }
}
