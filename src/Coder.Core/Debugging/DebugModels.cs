using System.Text.Json.Nodes;

namespace Coder.Core.Debugging;

/// <summary>
/// A debugger an extension brings (<c>coder.debuggers</c>): the debug adapter it runs (its program, with
/// <see cref="Arguments"/>), the launch <see cref="Type"/> it handles ("coreclr"), and the languages it debugs.
/// </summary>
public sealed record DebugAdapterDefinition(string Type, string Label, IReadOnlyList<string> Languages, string Program, IReadOnlyList<string> Arguments)
{
    /// <summary>Variables for the adapter's environment (its extension's <c>CODER_EXTENSION_FOLDER</c>...).</summary>
    public IReadOnlyDictionary<string, string?>? Environment { get; init; }

    /// <summary>The extension it came from (for messages).</summary>
    public string Source { get; init; } = string.Empty;
}

/// <summary>A breakpoint the user set: a line (zero-based), maybe with a condition, maybe turned off.</summary>
public sealed record SourceBreakpoint(string Path, int Line, string? Condition = null, bool Enabled = true);

/// <summary>What the adapter made of a breakpoint (it may move it to the nearest line with code).</summary>
public sealed record VerifiedBreakpoint(int Line, bool Verified, string? Message);

public sealed record DebugThread(int Id, string Name);

/// <summary>A stack frame; <see cref="Line"/> is zero-based, <see cref="Path"/> null for code without source.</summary>
public sealed record DebugStackFrame(int Id, string Name, string? Path, int Line, int Column);

public sealed record DebugScope(string Name, int VariablesReference, bool Expensive);

/// <summary>A variable (or an evaluation's result); <see cref="VariablesReference"/> above 0 means it has children.</summary>
public sealed record DebugVariable(string Name, string Value, string? Type, int VariablesReference, string? EvaluateName = null);

/// <summary>Why execution stopped: <c>breakpoint</c>, <c>step</c>, <c>exception</c>, <c>pause</c>, <c>entry</c>…</summary>
public sealed record DebugStop(string Reason, int? ThreadId, string? Description, string? Text);

/// <summary>An exception filter the adapter offers ("All exceptions", "User-unhandled exceptions").</summary>
public sealed record ExceptionFilter(string Id, string Label, bool Default);

/// <summary>A launch: the adapter type and the arguments sent with <c>launch</c> (or <c>attach</c>).</summary>
public sealed record LaunchConfiguration(string Name, string Type, string Request, JsonObject Arguments);
