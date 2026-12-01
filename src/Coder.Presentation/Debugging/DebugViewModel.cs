using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text.Json.Nodes;
using Coder.Core.Debugging;
using Coder.Core.Lsp;
using Coder.Core.Text;
using Coder.Presentation.Editors;
using Coder.Presentation.Mvvm;
using Coder.Presentation.Palette;
using Coder.Presentation.Workbench;

namespace Coder.Presentation.Debugging;

/// <summary>A line in the Debug Console: the program's output, the adapter's messages, or an evaluation and its result.</summary>
/// <param name="Kind"><c>stdout</c>, <c>stderr</c>, <c>console</c>, <c>input</c> (what the user typed) or <c>result</c>.</param>
public sealed record ConsoleEntry(string Kind, string Text);

/// <summary>A frame in the Call Stack.</summary>
public sealed record CallStackItem(DebugStackFrame Frame, int ThreadId)
{
    public string Location => Frame.Path is null ? "(no source)" : $"{Path.GetFileName(Frame.Path)}:{Frame.Line + 1}";

    /// <summary>The frame's method as written: the compiler's names for top-level code and local functions read as the source does.</summary>
    public string DisplayName => Readable(Frame.Name);

    /// <summary>
    /// <c>Program.&lt;&lt;Main&gt;$&gt;g__Add|0_0()</c> (a local function in top-level code) reads <c>Program.Add()</c>;
    /// <c>Program.&lt;Main&gt;$()</c> reads <c>Program.Main()</c>; lambdas (<c>&lt;Run&gt;b__0_0</c>) read <c>Run.lambda</c>.
    /// </summary>
    internal static string Readable(string name)
    {
        name = System.Text.RegularExpressions.Regex.Replace(name, @"<<?([A-Za-z_][\w]*)>\$?>g__([A-Za-z_][\w]*)\|\d+_\d+", "$2");
        name = System.Text.RegularExpressions.Regex.Replace(name, @"<([A-Za-z_][\w]*)>b__\d+(_\d+)?", "$1.lambda");
        name = System.Text.RegularExpressions.Regex.Replace(name, @"<([A-Za-z_][\w]*)>\$", "$1");
        name = System.Text.RegularExpressions.Regex.Replace(name, @"<([A-Za-z_][\w]*)>d__\d+", "$1"); // async state machines
        return name;
    }
}

/// <summary>A variable (or scope, or watch result) in the Variables tree; its children load when it is expanded.</summary>
public sealed class VariableNode(DebugVariable variable, Func<int, Task<IReadOnlyList<DebugVariable>>> load) : ObservableObject
{
    private bool _isExpanded;
    private bool _loaded;

    public string Name => variable.Name;

    public string Value => variable.Value;

    public string? Type => variable.Type;

    public bool HasChildren => variable.VariablesReference > 0;

    public ObservableCollection<VariableNode> Children { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value) && value && !_loaded)
            {
                _ = LoadAsync();
            }
        }
    }

    private async Task LoadAsync()
    {
        _loaded = true;
        try
        {
            foreach (var child in await load(variable.VariablesReference))
            {
                Children.Add(new VariableNode(child, load));
            }
        }
        catch (Exception exception) when (exception is DebugAdapterException or IOException)
        {
            Children.Add(new VariableNode(new DebugVariable("error", exception.Message, null, 0), load));
        }
    }
}

/// <summary>An expression the user watches; its value is re-evaluated whenever execution stops.</summary>
public sealed class WatchItem(string expression) : ObservableObject
{
    private string _value = "not available";

    public string Expression { get; } = expression;

    public string Value
    {
        get => _value;
        set => SetProperty(ref _value, value);
    }
}

/// <summary>
/// Run and Debug: starts a debug session with a debugger an extension brings (C# for Coder's netcoredbg), keeps the
/// breakpoints in sync with it, and shows where execution stopped, the call stack, variables, watches and the
/// Debug Console. Also F5, F9, F10, F11 and friends.
/// </summary>
public sealed class DebugViewModel : ObservableObject
{
    private const int MaxConsoleEntries = 5_000;

    private readonly WorkbenchViewModel _workbench;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private readonly HashSet<EditorTabViewModel> _watchedTabs = [];
    private DebugSession? _session;
    private CallStackItem? _selectedFrame;
    private (string Path, int Line)? _executionLine;
    private string _status = "Not debugging";
    private string? _lastConfiguration;
    private bool _noDebug;
    private Task _ending = Task.CompletedTask;

    public DebugViewModel(WorkbenchViewModel workbench, BreakpointStore breakpoints)
    {
        _workbench = workbench;
        Breakpoints = breakpoints;
        Breakpoints.Changed += (_, path) =>
        {
            if (_session is { State: not DebugState.Ended } session)
            {
                _ = session.SetBreakpointsAsync(path, Breakpoints.For(path));
            }

            OnPropertyChanged(nameof(BreakpointList));
            BreakpointsChanged?.Invoke(this, path);
        };
        workbench.Editors.Tabs.CollectionChanged += OnTabsChanged;
        workbench.Explorer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(workbench.Explorer.RootPath))
            {
                Breakpoints.Load(workbench.Explorer.RootPath);
            }
        };
        Breakpoints.Load(workbench.Explorer.RootPath);
    }

    public BreakpointStore Breakpoints { get; }

    /// <summary>For tests: debuggers to use instead of the installed extensions' ones.</summary>
    internal IReadOnlyList<DebugAdapterDefinition>? AdapterOverride { get; set; }

    /// <summary>A file's breakpoints changed (the editor redraws its gutter).</summary>
    public event EventHandler<string>? BreakpointsChanged;

    /// <summary>Where execution is stopped changed (the editor redraws the highlighted line).</summary>
    public event EventHandler? ExecutionLineChanged;

    /// <summary>The Debug Console got a line.</summary>
    public event EventHandler<ConsoleEntry>? ConsoleWritten;

    public bool IsDebugging => _session is { State: not DebugState.Ended };

    public bool IsPaused => _session is { State: DebugState.Stopped };

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>The line where execution stopped (zero-based), in the selected frame.</summary>
    public (string Path, int Line)? ExecutionLine => _executionLine;

    public ObservableCollection<CallStackItem> CallStack { get; } = [];

    public ObservableCollection<VariableNode> Variables { get; } = [];

    public ObservableCollection<WatchItem> Watches { get; } = [];

    public ObservableCollection<ConsoleEntry> Console { get; } = [];

    public IReadOnlyList<SourceBreakpoint> BreakpointList => Breakpoints.All.Values.SelectMany(l => l).OrderBy(b => b.Path, StringComparer.OrdinalIgnoreCase).ThenBy(b => b.Line).ToList();

    /// <summary>The frame shown in the editor and whose variables are listed; choosing another one moves there.</summary>
    public CallStackItem? SelectedFrame
    {
        get => _selectedFrame;
        set
        {
            if (SetProperty(ref _selectedFrame, value) && value is not null)
            {
                _ = ShowFrameAsync(value);
            }
        }
    }

    // Starting and stopping -------------------------------------------------------------------------------------

    /// <summary>F5: continues when paused, else starts debugging (Ctrl+F5: runs without debugging).</summary>
    public async Task StartOrContinueAsync(bool noDebug = false)
    {
        if (IsPaused)
        {
            await ContinueAsync();
            return;
        }

        if (IsDebugging)
        {
            _workbench.StatusBar.Message = "Already debugging. Stop it first (Shift+F5).";
            return;
        }

        var root = _workbench.Explorer.RootPath;
        if (root is null)
        {
            _workbench.StatusBar.Message = "Open a folder to debug its program.";
            return;
        }

        var adapters = AdapterOverride ?? _workbench.ExtensionHost?.DebugAdapters ?? [];
        var activeFile = _workbench.Editors.ActiveEditor?.FilePath;
        var activeLanguage = _workbench.Editors.ActiveEditor?.Language.Id;

        // .coder/launch.json first; else the debugger for the open file's language (or the only one).
        var configurations = LaunchConfigurations.Read(root, activeFile).Where(c => adapters.Any(a => a.Type == c.Type)).ToList();
        LaunchConfiguration? configuration = null;
        if (configurations.Count == 1)
        {
            configuration = configurations[0];
        }
        else if (configurations.Count > 1)
        {
            configuration = configurations.FirstOrDefault(c => c.Name == _lastConfiguration) ?? await PickConfigurationAsync(configurations);
            if (configuration is null)
            {
                return;
            }
        }

        DebugAdapterDefinition? adapter;
        if (configuration is not null)
        {
            adapter = adapters.First(a => a.Type == configuration.Type);
        }
        else
        {
            adapter = adapters.FirstOrDefault(a => activeLanguage is not null && a.Languages.Contains(activeLanguage)) ?? (adapters.Count == 1 ? adapters[0] : null);
            if (adapter is null)
            {
                _workbench.StatusBar.Message = adapters.Count == 0
                    ? "No debugger installed. Install one from Extensions (C# for Semi Coder debugs .NET)."
                    : "Open a file of the program to debug (several debuggers are installed).";
                return;
            }

            configuration = new LaunchConfiguration(adapter.Label, adapter.Type, "launch", new JsonObject { ["type"] = adapter.Type, ["request"] = "launch", ["name"] = adapter.Label });
        }

        var arguments = (JsonObject)configuration.Arguments.DeepClone();
        arguments["noDebug"] = noDebug;
        arguments["workspaceFolder"] = root;
        arguments["__sessionId"] = Guid.NewGuid().ToString("N");
        if (activeFile is not null)
        {
            arguments["activeFile"] = activeFile;
        }

        _lastConfiguration = configuration.Name;
        await StartAsync(adapter, configuration with { Arguments = arguments }, root, noDebug);
    }

    private async Task<LaunchConfiguration?> PickConfigurationAsync(IReadOnlyList<LaunchConfiguration> configurations)
    {
        var done = new TaskCompletionSource<LaunchConfiguration?>();
        _workbench.Palette.Pick(new PickProvider("Select a launch configuration (.coder/launch.json)", query => CommandPaletteViewModel.Rank(
            configurations.Select(c => new PaletteItem(c.Name, c.Type, null, () =>
            {
                done.TrySetResult(c);
                return Task.CompletedTask;
            })).ToList(), query))
        {
            Cancelled = () => done.TrySetResult(null),
        });
        return await done.Task;
    }

    private async Task StartAsync(DebugAdapterDefinition adapter, LaunchConfiguration configuration, string root, bool noDebug)
    {
        Console.Clear();
        _noDebug = noDebug;
        var session = new DebugSession(adapter, configuration, root, () => Breakpoints.All);
        _session = session;
        session.Output += (category, text) => Post(() =>
        {
            if (_session == session)
            {
                Write(category, text); // not a finished session's late output
            }
        });
        session.Stopped += stop => Post(() => _ = OnStoppedAsync(session, stop));
        session.Continued += () => Post(() =>
        {
            if (_session == session)
            {
                ClearStop();
                Status = $"Running: {configuration.Name}";
            }
        });
        session.Ended += exitCode => Post(() => OnEnded(session, exitCode));
        session.BreakpointsVerified += (path, verified) => Post(() => OnVerified(path, verified));

        Status = noDebug ? $"Starting {configuration.Name} (without debugging)…" : $"Starting {configuration.Name}…";
        Changed();
        _workbench.ShowPanel(PanelView.DebugConsole);
        try
        {
            await session.StartAsync(CancellationToken.None);
            if (_session == session && session.State == DebugState.Running)
            {
                Status = $"Running: {configuration.Name}";
            }
        }
        catch (Exception exception) when (exception is DebugAdapterException or IOException or TimeoutException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            Write("stderr", exception.Message + "\n");
            _workbench.StatusBar.Message = $"Couldn't start debugging: {exception.Message}";
            await session.DisposeAsync();
            if (_session == session)
            {
                _session = null;
                Status = "Not debugging";
                Changed();
            }
        }
    }

    /// <summary>Shift+F5: stops the program and the session.</summary>
    public async Task StopAsync()
    {
        if (_session is { } session)
        {
            Status = "Stopping…";
            await session.StopAsync();
        }
    }

    /// <summary>Ctrl+Shift+F5: stops, then starts the same way again.</summary>
    public async Task RestartAsync()
    {
        var noDebug = _noDebug;
        if (_session is { } session)
        {
            await session.StopAsync();
            await session.DisposeAsync();
        }

        await StartOrContinueAsync(noDebug);
    }

    private void OnEnded(DebugSession session, int? exitCode)
    {
        if (_session != session)
        {
            return;
        }

        Write("console", exitCode is { } code ? $"The program exited with code {code}.\n" : "Debugging ended.\n");
        _session = null;
        ClearStop();
        Status = "Not debugging";
        Changed();
        _ending = session.DisposeAsync().AsTask(); // closing Coder waits for it (ShutdownAsync)
    }

    // Stepping --------------------------------------------------------------------------------------------------

    private int? CurrentThread => _selectedFrame?.ThreadId ?? CallStack.FirstOrDefault()?.ThreadId;

    public Task ContinueAsync() => Step((s, t) => s.ContinueAsync(t));

    public Task StepOverAsync() => Step((s, t) => s.StepOverAsync(t));

    public Task StepIntoAsync() => Step((s, t) => s.StepIntoAsync(t));

    public Task StepOutAsync() => Step((s, t) => s.StepOutAsync(t));

    public async Task PauseAsync()
    {
        if (_session is { State: DebugState.Running } session)
        {
            var threads = await session.ThreadsAsync();
            if (threads.Count > 0 && threads[0] is { } thread)
            {
                await session.PauseAsync(thread.Id);
            }
        }
    }

    private async Task Step(Func<DebugSession, int, Task> step)
    {
        if (_session is { State: DebugState.Stopped } session && CurrentThread is { } thread)
        {
            try
            {
                await step(session, thread);
            }
            catch (DebugAdapterException exception)
            {
                _workbench.StatusBar.Message = exception.Message;
            }
        }
    }

    private async Task OnStoppedAsync(DebugSession session, DebugStop stop)
    {
        if (_session != session)
        {
            return;
        }

        try
        {
            var threads = stop.ThreadId is null ? await session.ThreadsAsync() : null;
            var threadId = stop.ThreadId ?? (threads is { Count: > 0 } ? threads[0].Id : null);
            if (threadId is null)
            {
                return;
            }

            var frames = await session.StackTraceAsync(threadId.Value);
            CallStack.Clear();
            foreach (var frame in frames)
            {
                CallStack.Add(new CallStackItem(frame, threadId.Value));
            }

            Status = stop.Reason switch
            {
                "breakpoint" => "Paused on breakpoint",
                "exception" => $"Paused on exception{(stop.Text is { Length: > 0 } text ? $": {text}" : stop.Description is { Length: > 0 } description ? $": {description}" : string.Empty)}",
                "step" => "Paused after step",
                "entry" => "Paused on entry",
                _ => "Paused",
            };
            if (stop.Reason == "exception" && (stop.Text ?? stop.Description) is { Length: > 0 } exceptionText)
            {
                Write("stderr", $"Exception: {exceptionText}\n");
            }

            // The first frame with source code: the user's own (library frames without source are skipped).
            _selectedFrame = null;
            SelectedFrame = CallStack.FirstOrDefault(c => c.Frame.Path is not null && File.Exists(c.Frame.Path)) ?? CallStack.FirstOrDefault();
            Changed();
            await RefreshWatchesAsync();
        }
        catch (Exception exception) when (exception is DebugAdapterException or IOException)
        {
            Write("stderr", $"Couldn't read where it stopped: {exception.Message}\n");
        }
    }

    private async Task ShowFrameAsync(CallStackItem item)
    {
        var session = _session;
        _executionLine = item.Frame.Path is { } path && File.Exists(path) ? (path, item.Frame.Line) : null;
        ExecutionLineChanged?.Invoke(this, EventArgs.Empty);
        if (_executionLine is { } line)
        {
            await _workbench.RevealAsync(line.Path, new TextRange(new TextPosition(line.Line, item.Frame.Column), new TextPosition(line.Line, item.Frame.Column)));
        }

        Variables.Clear();
        if (session is null)
        {
            return;
        }

        try
        {
            foreach (var scope in await session.ScopesAsync(item.Frame.Id))
            {
                var node = new VariableNode(new DebugVariable(scope.Name, string.Empty, null, scope.VariablesReference), session.VariablesAsync);
                Variables.Add(node);
                node.IsExpanded = !scope.Expensive && Variables.Count == 1; // the first scope (Locals) open
            }
        }
        catch (Exception exception) when (exception is DebugAdapterException or IOException)
        {
            Write("stderr", $"Couldn't read the variables: {exception.Message}\n");
        }

        await RefreshWatchesAsync();
    }

    private void ClearStop()
    {
        CallStack.Clear();
        Variables.Clear();
        _selectedFrame = null;
        OnPropertyChanged(nameof(SelectedFrame));
        if (_executionLine is not null)
        {
            _executionLine = null;
            ExecutionLineChanged?.Invoke(this, EventArgs.Empty);
        }

        foreach (var watch in Watches)
        {
            watch.Value = "not available";
        }

        Changed();
    }

    // Watches, the console and hovers ---------------------------------------------------------------------------

    public void AddWatch(string expression)
    {
        if (expression.Trim() is { Length: > 0 } trimmed)
        {
            Watches.Add(new WatchItem(trimmed));
            _ = RefreshWatchesAsync();
        }
    }

    public void RemoveWatch(WatchItem watch) => Watches.Remove(watch);

    private async Task RefreshWatchesAsync()
    {
        foreach (var watch in Watches.ToList())
        {
            watch.Value = await EvaluateTextAsync(watch.Expression, "watch") ?? "not available";
        }
    }

    /// <summary>The Debug Console's input: evaluates in the selected frame and prints the result.</summary>
    public async Task EvaluateAsync(string expression)
    {
        if (expression.Trim() is not { Length: > 0 } trimmed)
        {
            return;
        }

        Write("input", $"> {trimmed}\n");
        if (_session is not { State: DebugState.Stopped })
        {
            Write("stderr", "Pause the program first (a breakpoint, or Pause) to evaluate expressions.\n");
            return;
        }

        var result = await EvaluateTextAsync(trimmed, "repl", reportErrors: true);
        if (result is not null)
        {
            Write("result", result + "\n");
        }
    }

    /// <summary>A variable's value for the editor's hover while paused; null when it isn't one.</summary>
    public Task<string?> HoverValueAsync(string expression) =>
        _session is { State: DebugState.Stopped } ? EvaluateTextAsync(expression, "hover") : Task.FromResult<string?>(null);

    private async Task<string?> EvaluateTextAsync(string expression, string context, bool reportErrors = false)
    {
        if (_session is not { State: DebugState.Stopped } session)
        {
            return null;
        }

        try
        {
            var result = await session.EvaluateAsync(expression, _selectedFrame?.Frame.Id, context);
            return result.Type is { Length: > 0 } type && context != "hover" ? $"{result.Value}  ({type})" : result.Value;
        }
        catch (Exception exception) when (exception is DebugAdapterException or IOException)
        {
            if (reportErrors)
            {
                Write("stderr", exception.Message + "\n");
            }

            return null;
        }
    }

    private void Write(string kind, string text)
    {
        var entry = new ConsoleEntry(kind, text);
        Console.Add(entry);
        while (Console.Count > MaxConsoleEntries)
        {
            Console.RemoveAt(0);
        }

        ConsoleWritten?.Invoke(this, entry);
    }

    public void ClearConsole() => Console.Clear();

    // Breakpoints -----------------------------------------------------------------------------------------------

    /// <summary>F9: a breakpoint on the caret's line, or off.</summary>
    public void ToggleBreakpointAtCaret()
    {
        if (_workbench.Editors.ActiveEditor is { FilePath: { } path } editor)
        {
            Breakpoints.Toggle(path, editor.Editor.CaretPosition.Line);
        }
        else
        {
            _workbench.StatusBar.Message = "Open a saved file to set a breakpoint.";
        }
    }

    private void OnVerified(string path, IReadOnlyList<VerifiedBreakpoint> verified)
    {
        // A breakpoint the adapter moved (to the nearest line with code) moves in the editor too.
        var mine = Breakpoints.For(path).Where(b => b.Enabled).OrderBy(b => b.Line).ToList();
        for (var i = 0; i < Math.Min(mine.Count, verified.Count); i++)
        {
            if (verified[i].Verified && verified[i].Line != mine[i].Line && Breakpoints.At(path, verified[i].Line) is null)
            {
                Breakpoints.Remove(path, mine[i].Line);
                Breakpoints.Set(mine[i] with { Line = verified[i].Line });
            }
        }
    }

    /// <summary>Breakpoints follow the lines they're on as the file is edited.</summary>
    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var tab in _workbench.Editors.Tabs.OfType<EditorTabViewModel>().Where(t => _watchedTabs.Add(t)))
        {
            tab.Document.Changed += (_, change) =>
            {
                if (tab.FilePath is { } path)
                {
                    Breakpoints.Shift(path, change);
                }
            };
        }

        _watchedTabs.RemoveWhere(t => !_workbench.Editors.Tabs.Contains(t));
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(IsDebugging));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(SelectedFrame));
    }

    private void Post(Action action)
    {
        if (_context is null)
        {
            action();
        }
        else
        {
            _context.Post(_ => action(), null);
        }
    }

    /// <summary>Stops a running session (Coder is closing).</summary>
    public async Task ShutdownAsync()
    {
        if (_session is { } session)
        {
            await session.DisposeAsync();
        }

        await _ending; // a session that just ended is still closing its adapter
    }
}
