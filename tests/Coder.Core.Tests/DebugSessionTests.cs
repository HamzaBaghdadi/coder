using System.Text.Json.Nodes;
using System.Threading.Channels;
using Coder.Core.Debugging;

namespace Coder.Core.Tests;

/// <summary>
/// A real debug session with C# for Coder's adapter (netcoredbg, downloaded on first use): build and start a
/// console app, stop at a breakpoint, read locals, evaluate, step, then run to the end with the output.
/// Needs the C# extension's program built next to this repository (or CODER_CSHARP_ADAPTER); skipped otherwise.
/// </summary>
public sealed class DebugSessionTests
{
    private const string Program = """
        var numbers = new[] { 3, 4, 5 };
        var total = 0;
        foreach (var n in numbers)
        {
            total = Add(total, n);
        }

        Console.WriteLine($"Total: {total}");
        return 0;

        static int Add(int a, int b)
        {
            var sum = a + b;
            return sum;
        }

        """;

    [Fact]
    public async Task Debugs_a_dotnet_program_with_the_csharp_extensions_adapter()
    {
        var adapter = Environment.GetEnvironmentVariable("CODER_CSHARP_ADAPTER") is { Length: > 0 } configured
            ? configured
            : Path.GetFullPath(Path.Combine(RepositoryRoot(), "..", "coder-extensions", "programs", "csharp", "bin", "Debug", "net10.0", "csharp.exe"));
        if (!File.Exists(adapter))
        {
            Assert.Skip("The C# extension's program isn't built (coder-extensions/programs/csharp).");
            return;
        }

        var cancellation = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("coder-debug-session-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "App.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                  </PropertyGroup>
                </Project>
                """, cancellation);
            var program = Path.Combine(folder, "Program.cs");
            await File.WriteAllTextAsync(program, Program, cancellation);

            var breakpoints = new Dictionary<string, IReadOnlyList<SourceBreakpoint>> { [program] = [new SourceBreakpoint(program, 12)] }; // var sum = a + b;
            var launch = new LaunchConfiguration(".NET", "coreclr", "launch",
                new JsonObject { ["type"] = "coreclr", ["request"] = "launch", ["workspaceFolder"] = folder, ["activeFile"] = program });
            await using var session = new DebugSession(new DebugAdapterDefinition("coreclr", ".NET", ["csharp"], adapter, ["dap"]), launch, folder, () => breakpoints);
            var stops = Channel.CreateUnbounded<DebugStop>();
            var ended = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var output = new System.Text.StringBuilder();
            session.Output += (_, text) =>
            {
                lock (output)
                {
                    output.Append(text);
                }
            };
            session.Stopped += stop => stops.Writer.TryWrite(stop);
            session.Ended += code => ended.TrySetResult(code);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromMinutes(4)); // the first run downloads netcoredbg and builds
            await session.StartAsync(timeout.Token);

            var stop = await stops.Reader.ReadAsync(timeout.Token);
            Assert.Equal("breakpoint", stop.Reason);
            var thread = stop.ThreadId ?? (await session.ThreadsAsync())[0].Id;
            var frame = (await session.StackTraceAsync(thread))[0];
            Assert.Equal(12, frame.Line);
            Assert.Equal(program, frame.Path, StringComparer.OrdinalIgnoreCase);
            var locals = await session.VariablesAsync((await session.ScopesAsync(frame.Id))[0].VariablesReference);
            Assert.Equal(["a=0", "b=3", "sum=0"], locals.Select(v => $"{v.Name}={v.Value}"));
            Assert.Equal("30", (await session.EvaluateAsync("a + b * 10", frame.Id, "repl")).Value);

            await session.StepOverAsync(thread);
            stop = await stops.Reader.ReadAsync(timeout.Token);
            Assert.Equal("step", stop.Reason);
            frame = (await session.StackTraceAsync(thread))[0];
            Assert.Equal(13, frame.Line);
            locals = await session.VariablesAsync((await session.ScopesAsync(frame.Id))[0].VariablesReference);
            Assert.Contains(locals, v => v is { Name: "sum", Value: "3" });

            breakpoints[program] = [];
            await session.SetBreakpointsAsync(program, []);
            await session.ContinueAsync(thread);
            Assert.Equal(0, await ended.Task.WaitAsync(timeout.Token));
            lock (output)
            {
                Assert.Contains("Total: 12", output.ToString(), StringComparison.Ordinal);
            }
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // a build output still locked for a moment: the temp folder is cleaned later
            }
        }
    }

    private static string RepositoryRoot([System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(sourceFile)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Coder.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Coder.sln not found.");
    }
}
