using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Coder.App.Editor;
using Coder.App.Workbench;
using Coder.Core.Debugging;
using Coder.Presentation.Commands;
using Coder.Presentation.Workbench;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    private const string DebugSample = """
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

    /// <summary>
    /// Breakpoints without a debugger: a click left of a line number sets a red dot (and a second click
    /// removes it), F9 toggles the caret's line, and the Breakpoints section lists them; Run and Debug, the
    /// Debug Console tab and the debug keys are there.
    /// </summary>
    [AvaloniaFact]
    public async Task Breakpoints_are_set_from_the_gutter_and_listed()
    {
        var folder = Directory.CreateTempSubdirectory("coder-breakpoints-").FullName;
        var (window, workbench) = CreateWindow();
        try
        {
            var path = Path.Combine(folder, "Program.cs");
            await File.WriteAllTextAsync(path, DebugSample, TestContext.Current.CancellationToken);
            workbench.OpenFolder(folder);
            window.Show();
            await workbench.OpenFileAsync(path);
            Render(window);
            var view = window.GetVisualDescendants().OfType<EditorView>().Single();
            Point At(Point inView) => view.TranslatePoint(inView, window)!.Value;

            window.MouseMove(At(view.BreakpointCenter(4)));
            window.MouseDown(At(view.BreakpointCenter(4)), MouseButton.Left);
            window.MouseUp(At(view.BreakpointCenter(4)), MouseButton.Left);
            Render(window);
            Assert.Equal(BreakpointGlyph.Enabled, view.ShownBreakpoint(4));
            Assert.Equal(4, Assert.Single(workbench.Debug.BreakpointList).Line);

            var editor = workbench.Editors.ActiveEditor!.Editor;
            editor.SetCaret(editor.Document.GetLineStart(12) + 4);
            await workbench.Commands.ExecuteAsync(CommandIds.ToggleBreakpoint);
            Assert.Equal([4, 12], workbench.Debug.BreakpointList.Select(b => b.Line));

            workbench.ShowSideBarView(SideBarView.RunAndDebug);
            workbench.ShowPanel(PanelView.DebugConsole);
            Render(window);
            Save(window, "debug-breakpoints");
            Assert.True(window.GetVisualDescendants().OfType<RunAndDebugView>().Single().IsVisible);
            Assert.True(window.GetVisualDescendants().OfType<DebugConsoleView>().Single().IsVisible);
            Assert.False(window.GetVisualDescendants().OfType<DebugToolbar>().Single().IsVisible); // only while debugging
            Assert.Equal("F5", workbench.Commands.Get(CommandIds.StartDebugging).KeyBinding);

            // A second click on the dot removes it.
            window.MouseDown(At(view.BreakpointCenter(4)), MouseButton.Left);
            window.MouseUp(At(view.BreakpointCenter(4)), MouseButton.Left);
            Render(window);
            Assert.Equal(BreakpointGlyph.None, view.ShownBreakpoint(4));
            Assert.Equal([12], workbench.Debug.BreakpointList.Select(b => b.Line));
        }
        finally
        {
            window.Close();
            DeleteFolder(folder);
        }
    }

    /// <summary>
    /// A real debug session through the window, with C# for Coder's adapter (netcoredbg): F5 builds and starts
    /// the program, it stops at the breakpoint (yellow arrow and line), Variables shows the locals, the Debug
    /// Console evaluates, F10 steps, and F5 runs it to the end, its output in the console.
    /// Needs the C# extension's program built next to this repository (or CODER_CSHARP_ADAPTER).
    /// </summary>
    [AvaloniaFact]
    public async Task Debugs_a_dotnet_program_end_to_end()
    {
        var adapter = Environment.GetEnvironmentVariable("CODER_CSHARP_ADAPTER") is { Length: > 0 } configured
            ? configured
            : Path.GetFullPath(Path.Combine(RepositoryRoot, "..", "coder-extensions", "programs", "csharp", "bin", "Debug", "net10.0", "csharp.exe"));
        if (!File.Exists(adapter))
        {
            Assert.Skip("The C# extension's program isn't built (coder-extensions/programs/csharp).");
            return;
        }

        var folder = Directory.CreateTempSubdirectory("coder-debug-").FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "App.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
            </Project>
            """, TestContext.Current.CancellationToken);
        var program = Path.Combine(folder, "Program.cs");
        await File.WriteAllTextAsync(program, DebugSample, TestContext.Current.CancellationToken);

        var (window, workbench) = CreateWindow();
        workbench.Debug.AdapterOverride = [new DebugAdapterDefinition("coreclr", ".NET", ["csharp"], adapter, ["dap"])];
        try
        {
            workbench.OpenFolder(folder);
            window.Show();
            await workbench.OpenFileAsync(program);
            workbench.Debug.Breakpoints.Toggle(program, 12); // var sum = a + b;
            workbench.ShowSideBarView(SideBarView.RunAndDebug);

            await workbench.Commands.ExecuteAsync(CommandIds.StartDebugging);
            await WaitUntil(() => workbench.Debug.IsPaused, () => string.Join("", workbench.Debug.Console.Select(c => c.Text)), seconds: 180);
            await WaitUntil(() => workbench.Debug.Variables.Count > 0 && workbench.Debug.Variables[0].Children.Count >= 3, seconds: 30);
            Render(window);

            var view = window.GetVisualDescendants().OfType<EditorView>().Single();
            Assert.Equal(12, view.ShownExecutionLine);
            Assert.Equal(BreakpointGlyph.Enabled, view.ShownBreakpoint(12));
            Assert.Equal(["a=0", "b=3", "sum=0"], workbench.Debug.Variables[0].Children.Select(v => $"{v.Name}={v.Value}").Take(3));
            Assert.Contains("Add", workbench.Debug.CallStack[0].Frame.Name, StringComparison.Ordinal);
            Assert.True(window.GetVisualDescendants().OfType<DebugToolbar>().Single().IsVisible);
            Save(window, "debug-paused");

            await workbench.Debug.EvaluateAsync("a + b * 10");
            Assert.Equal("30  (int)", workbench.Debug.Console.Last().Text.Trim()); // the value and its type

            await workbench.Commands.ExecuteAsync(CommandIds.StepOver);
            await WaitUntil(() => workbench.Debug.IsPaused && workbench.Debug.ExecutionLine?.Line == 13, seconds: 30);
            await WaitUntil(() => workbench.Debug.Variables.Count > 0 && workbench.Debug.Variables[0].Children.Any(v => v is { Name: "sum", Value: "3" }), seconds: 30);
            workbench.ShowPanel(PanelView.DebugConsole);
            Render(window);
            Save(window, "debug-stepped");

            workbench.Debug.Breakpoints.RemoveAll();
            await workbench.Commands.ExecuteAsync(CommandIds.StartDebugging); // F5 while paused: continue
            await WaitUntil(() => !workbench.Debug.IsDebugging, seconds: 60);
            Assert.Contains(workbench.Debug.Console, entry => entry.Text.Contains("Total: 12", StringComparison.Ordinal));
            Assert.Null(view.ShownExecutionLine);
            Render(window);
            Save(window, "debug-ended");
        }
        finally
        {
            await workbench.Debug.ShutdownAsync();
            window.Close();
            DeleteFolder(folder);
        }
    }
}

public sealed class DebugNamesTests
{
    [Theory]
    [InlineData("Program.<<Main>$>g__Add|0_0()", "Program.Add()")]
    [InlineData("Program.<Main>$()", "Program.Main()")]
    [InlineData("Shop.Orders.<Run>b__0_0()", "Shop.Orders.Run.lambda()")]
    [InlineData("Shop.Api.<LoadAsync>d__4.MoveNext()", "Shop.Api.LoadAsync.MoveNext()")]
    [InlineData("Shop.Cart.Total()", "Shop.Cart.Total()")]
    public void Call_stack_names_read_as_the_source(string frame, string shown) =>
        Assert.Equal(shown, Coder.Presentation.Debugging.CallStackItem.Readable(frame));

    [Theory]
    [InlineData("var x = order.Customer.Name;", 25, "order.Customer.Name")] // on "Name"
    [InlineData("var x = order.Customer.Name;", 15, "order.Customer")] // on "Customer"
    [InlineData("var x = order.Customer.Name;", 8, "order")]
    [InlineData("var x = 42;", 9, null)]
    [InlineData("var x = (a + b);", 11, null)] // on "+"
    public void Hovers_evaluate_the_member_chain_under_the_pointer(string text, int offset, string? expression) =>
        Assert.Equal(expression, Coder.App.Editor.LanguageOverlay.HoverExpression(text, offset));
}
