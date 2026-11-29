using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Coder.Core.Extensions;
using Coder.Core.Files;
using Coder.Core.Lsp;
using Coder.Core.Text;
using Coder.Presentation.Editors;
using Coder.Presentation.Palette;
using Coder.Presentation.Services;
using Coder.Presentation.Workbench;

namespace Coder.Presentation.Extensions;

/// <summary>
/// The Editor API extension programs call (documented in <c>tools/registry/EXTENSION-API.md</c>):
/// folders, open editors and the selection, opening and saving files, a change for the user to accept
/// in a diff, diagnostics, terminals (a shell, or a program run directly), messages and questions with buttons. Positions are zero-based lines and UTF-16 columns,
/// like LSP. It also tells programs when the active editor, the selection or the folder change.
/// Everything here runs on the UI thread (the host marshals requests).
/// </summary>
public sealed class EditorApi : IEditorApi, IDisposable
{
    private static readonly TimeSpan SelectionDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan DiagnosticsDelay = TimeSpan.FromMilliseconds(150);
    private CancellationTokenSource? _diagnosticsDelay;
    /// <summary>At most this many buttons in a <c>window/showMessageRequest</c> question.</summary>
    public const int MaxActions = 4;

    private readonly WorkbenchViewModel _workbench;
    private readonly IDialogService _dialogs;
    private readonly DocumentEditApplier _applier;
    private EditorTabViewModel? _tracked;
    private CancellationTokenSource? _selectionDelay;

    public EditorApi(WorkbenchViewModel workbench, IFileSystem fileSystem, IDialogService dialogs)
    {
        _workbench = workbench;
        _dialogs = dialogs;
        _applier = new DocumentEditApplier(workbench.Editors, fileSystem, changes => workbench.Languages.NotifyFilesChanged(changes));
        FileSystem = fileSystem;
        workbench.Editors.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditorGroupViewModel.ActiveEditor))
            {
                TrackActiveEditor();
            }
        };
        workbench.Languages.DiagnosticsChanged += (_, _) => OnDiagnosticsChanged();
        workbench.Explorer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Coder.Presentation.Explorer.ExplorerViewModel.RootPath))
            {
                Notification?.Invoke(this, ("workspace/foldersChanged", new JsonObject { ["folders"] = Folders() }));
            }
        };
        TrackActiveEditor();
    }

    public event EventHandler<(string Method, JsonNode? Parameters)>? Notification;

    private IFileSystem FileSystem { get; }

    public IReadOnlyCollection<string> Methods { get; } =
    [
        "workspace/folders", "editor/open", "editor/list", "editor/selection", "editor/text", "editor/save", "editor/isDirty",
        "diff/review", "diff/close", "diff/closeAll", "diagnostics/get", "terminal/create", "window/showMessage",
        "window/showMessageRequest", "editor/setDecorations", "editor/clearDecorations",
        "panel/show", "panel/close", "window/showOpenDialog", "view/show", "chat/addSelection",
        "window/showInputBox", "window/showQuickPick",
    ];

    /// <summary>At most this many items in one <c>window/showQuickPick</c>.</summary>
    public const int MaxQuickPickItems = 5_000;

    /// <summary>
    /// <c>window/showInputBox</c> <c>{prompt, value?, placeholder?}</c>: asks for a line of text in the command palette.
    /// Returns <c>{value}</c> when the user presses Enter, null when they dismiss it (Escape).
    /// </summary>
    private Task<JsonNode?> InputAsync(InstalledExtension extension, JsonElement p, CancellationToken cancellationToken)
    {
        var prompt = String(p, "prompt") is { Length: > 0 } text ? text : throw new ArgumentException("window/showInputBox needs a \"prompt\".");
        var placeholder = String(p, "placeholder");
        var done = new TaskCompletionSource<JsonNode?>();
        _workbench.Palette.Pick(
            new PickProvider($"{prompt} (Enter to confirm, Escape to cancel)", query =>
            [
                new PaletteItem(query.Length > 0 ? query : placeholder ?? "Type here", $"{prompt} · {extension.DisplayName}", null, () =>
                {
                    done.TrySetResult(new JsonObject { ["value"] = query });
                    return Task.CompletedTask;
                }),
            ])
            {
                Cancelled = () => done.TrySetResult(null),
            },
            String(p, "value") ?? string.Empty);
        return WithdrawOnCancel(done, cancellationToken);
    }

    /// <summary>
    /// <c>window/showQuickPick</c> <c>{items: [{label, description?, detail?, ...}], placeholder?}</c>: a list in the
    /// command palette, filtered as the user types. Returns the item picked (the object sent, extra fields
    /// included), or null when dismissed.
    /// </summary>
    private Task<JsonNode?> QuickPickAsync(InstalledExtension extension, JsonElement p, CancellationToken cancellationToken)
    {
        if (!p.TryGetProperty("items", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException("window/showQuickPick needs \"items\".");
        }

        var done = new TaskCompletionSource<JsonNode?>();
        var items = new List<PaletteItem>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || String(item, "label") is not { Length: > 0 } label)
            {
                throw new ArgumentException("Each item needs a \"label\".");
            }

            var raw = item.GetRawText();
            items.Add(new PaletteItem(label, String(item, "description") ?? string.Empty, String(item, "detail"), () =>
            {
                done.TrySetResult(JsonNode.Parse(raw));
                return Task.CompletedTask;
            }));
        }

        if (items.Count > MaxQuickPickItems)
        {
            throw new ArgumentException($"At most {MaxQuickPickItems} items.");
        }

        var placeholder = String(p, "placeholder") is { Length: > 0 } text ? text : $"Pick one ({extension.DisplayName})";
        _workbench.Palette.Pick(new PickProvider(placeholder, query => CommandPaletteViewModel.Rank(items, query))
        {
            Cancelled = () => done.TrySetResult(null),
        });
        return WithdrawOnCancel(done, cancellationToken);
    }

    /// <summary>The program withdrew its question (<c>$/cancelRequest</c>): close the palette, answer null.</summary>
    private Task<JsonNode?> WithdrawOnCancel(TaskCompletionSource<JsonNode?> done, CancellationToken cancellationToken)
    {
        if (cancellationToken.CanBeCanceled)
        {
            // Requests are handled on the UI thread: the callback goes back there to close the palette.
            var registration = cancellationToken.Register(() =>
            {
                if (done.TrySetResult(null))
                {
                    _workbench.Palette.Close();
                }
            }, useSynchronizationContext: true);
            _ = done.Task.ContinueWith(_ => registration.Dispose(), TaskScheduler.Default);
        }

        return done.Task;
    }

    /// <summary>Something only one program hears (an event in its panel).</summary>
    public event EventHandler<(string ExtensionId, string Method, JsonNode? Parameters)>? TargetedNotification;

    /// <summary>At most this many decorations in one <c>editor/setDecorations</c>.</summary>
    public const int MaxDecorations = 10_000;

    /// <summary>A stopped program's decorations go with it.</summary>
    public void Forget(InstalledExtension extension) => _workbench.Decorations.Clear(extension.Id);

    public JsonObject InitializeParameters() => new()
    {
        ["coderVersion"] = typeof(EditorApi).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0",
        ["pid"] = Environment.ProcessId,
        ["platform"] = Platform.RuntimeId,
        ["workspaceFolders"] = Folders(),
    };

    public void Dispose()
    {
        _selectionDelay?.Dispose();
        _diagnosticsDelay?.Dispose();
    }

    public async Task<JsonNode?> HandleAsync(InstalledExtension extension, string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        var p = parameters;
        switch (method)
        {
            case "workspace/folders":
                return new JsonObject { ["folders"] = Folders() };

            case "editor/open":
                return await OpenAsync(Path(p), p.TryGetProperty("range", out var range) ? Range(range) : null, !p.TryGetProperty("focus", out var focus) || focus.ValueKind != JsonValueKind.False);

            case "editor/list":
                return new JsonObject
                {
                    ["editors"] = new JsonArray(_workbench.Editors.Tabs.OfType<EditorTabViewModel>().Select(tab => (JsonNode)new JsonObject
                    {
                        ["path"] = tab.FilePath,
                        ["title"] = tab.Title,
                        ["languageId"] = tab.Language.Id,
                        ["isActive"] = tab.IsActive,
                        ["isDirty"] = tab.IsDirty,
                    }).ToArray()),
                };

            case "editor/selection":
                return _workbench.Editors.ActiveEditor is { } active ? Selection(active) : null;

            case "editor/text":
                return _workbench.Editors.FindTab(Path(p)) is { } open
                    ? new JsonObject { ["text"] = open.Document.GetText(), ["isOpen"] = true }
                    : FileSystem.Exists(Path(p)) ? new JsonObject { ["text"] = (await FileSystem.ReadTextAsync(Path(p), cancellationToken)).Text, ["isOpen"] = false } : null;

            case "editor/save":
                return new JsonObject { ["saved"] = _workbench.Editors.FindTab(Path(p)) is { } toSave && await _workbench.Editors.SaveAsync(toSave) };

            case "editor/isDirty":
                return _workbench.Editors.FindTab(Path(p)) is { } tab
                    ? new JsonObject { ["isOpen"] = true, ["isDirty"] = tab.IsDirty }
                    : new JsonObject { ["isOpen"] = false, ["isDirty"] = false };

            case "diff/review":
                return await ReviewAsync(extension, p, cancellationToken);

            case "diff/close":
                return new JsonObject { ["closed"] = await CloseDiffsAsync(t => t.ReviewName == String(p, "title")) };

            case "diff/closeAll":
                return new JsonObject { ["closed"] = await CloseDiffsAsync(t => t.ModifiedLabel == extension.DisplayName) };

            case "diagnostics/get":
                return Diagnostics(String(p, "path"));

            case "terminal/create":
                var environment = p.TryGetProperty("env", out var env) && env.ValueKind == JsonValueKind.Object
                    ? env.EnumerateObject().Where(v => v.Value.ValueKind == JsonValueKind.String).ToDictionary(v => v.Name, v => v.Value.GetString()!)
                    : [];
                var view = String(p, "view");
                if (view is not null && extension.Views.All(v => v.Id != view))
                {
                    throw new ArgumentException($"{view} isn't one of {extension.DisplayName}'s views (coder.views).");
                }

                var (program, arguments) = Program(p);
                _workbench.OpenTerminal(
                    new TerminalRequest(String(p, "name") ?? extension.DisplayName, String(p, "command"), String(p, "cwd"), environment)
                    {
                        View = view,
                        Message = String(p, "message"),
                        Program = program,
                        Arguments = arguments,
                    },
                    replace: p.TryGetProperty("replace", out var replace) && replace.ValueKind == JsonValueKind.True);
                return new JsonObject();

            case "window/showMessage":
                _workbench.StatusBar.Message = String(p, "text") ?? string.Empty;
                return new JsonObject();

            case "window/showMessageRequest":
                return await AskAsync(extension, p, cancellationToken);

            case "window/showInputBox":
                return await InputAsync(extension, p, cancellationToken);

            case "window/showQuickPick":
                return await QuickPickAsync(extension, p, cancellationToken);

            case "editor/setDecorations":
                _workbench.Decorations.Set(extension.Id, Path(p), Decorations(p));
                return new JsonObject();

            case "editor/clearDecorations":
                _workbench.Decorations.Clear(extension.Id);
                return new JsonObject();

            case "panel/show":
                ShowPanel(extension, p);
                return new JsonObject();

            case "panel/close":
                return new JsonObject { ["closed"] = await ClosePanelAsync(extension, p) };

            case "window/showOpenDialog":
                var picked = await _dialogs.PickFilesAsync(
                    String(p, "title") ?? $"{extension.DisplayName}: choose a file",
                    p.ValueKind == JsonValueKind.Object && p.TryGetProperty("multiple", out var multiple) && multiple.ValueKind == JsonValueKind.True);
                return new JsonObject { ["paths"] = new JsonArray([.. picked.Select(path => (JsonNode)path)]) };

            case "view/show":
                var shown = OwnView(extension, String(p, "view"));
                if (shown.IsPrimary)
                {
                    _workbench.ShowPrimaryView(shown.Id);
                }
                else
                {
                    _workbench.ShowSecondaryView(shown.Id);
                }

                if (_workbench.AgentChat(shown) is { } shownChat)
                {
                    shownChat.Focus();
                }

                return new JsonObject();

            case "chat/addSelection":
                var target = OwnView(extension, String(p, "view"));
                if (_workbench.AgentChat(target) is not { } chat)
                {
                    throw new ArgumentException($"{target.Id} isn't a chat view (\"type\": \"agent\").");
                }

                _workbench.ShowSecondaryView(target.Id);
                var added = chat.AddActiveSelection();
                chat.Focus();
                return new JsonObject { ["added"] = added };

            default:
                throw new InvalidOperationException($"Unknown method {method}.");
        }
    }

    // Requests ----------------------------------------------------------------------------------

    private async Task<JsonNode?> OpenAsync(string path, TextRange? range, bool focus)
    {
        var before = _workbench.Editors.ActiveTab;
        if (range is { } r)
        {
            await _workbench.RevealAsync(path, r);
        }
        else
        {
            await _workbench.OpenFileAsync(path);
        }

        var tab = _workbench.Editors.FindTab(path) ?? throw new IOException($"{path} couldn't be opened.");
        if (!focus && before is not null && _workbench.Editors.Tabs.Contains(before))
        {
            _workbench.Editors.ActiveTab = before; // opened behind the current one
        }

        return new JsonObject { ["path"] = tab.FilePath, ["languageId"] = tab.Language.Id, ["lineCount"] = tab.Document.LineCount };
    }

    /// <summary>
    /// Shows the proposal in a diff tab with Accept / Reject and waits. Accepted: the change is written
    /// like a hand edit (open file: one undo step, then saved). The program's cancellation (or another
    /// proposal for the same file) closes it as rejected.
    /// </summary>
    private async Task<JsonNode?> ReviewAsync(InstalledExtension extension, JsonElement p, CancellationToken cancellationToken)
    {
        var path = Path(p);
        var proposed = String(p, "proposed") ?? throw new ArgumentException("diff/review needs \"proposed\".");
        var original = String(p, "original")
                       ?? _workbench.Editors.FindTab(path)?.Document.GetText()
                       ?? (FileSystem.Exists(path) ? (await FileSystem.ReadTextAsync(path, cancellationToken)).Text : null);
        var review = new DiffReview();
        var diff = new DiffTabViewModel(path, original is null ? "New File" : "Current", original ?? string.Empty, extension.DisplayName, proposed)
        {
            Review = review,
            ReviewName = String(p, "title"),
        };
        _workbench.Editors.OpenDiff(diff);

        bool accepted;
        await using (cancellationToken.Register(() => _ = CloseDiffsAsync(t => ReferenceEquals(t, diff))))
        {
            accepted = await review.Decision;
        }

        if (accepted)
        {
            if (!p.TryGetProperty("apply", out var apply) || apply.ValueKind != JsonValueKind.False)
            {
                await _applier.ApplyAsync(path, proposed); // else the program writes it (Claude Code does)
            }

            await CloseDiffsAsync(t => ReferenceEquals(t, diff));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new JsonObject { ["accepted"] = accepted, ["text"] = accepted ? proposed : null };
    }

    /// <summary>
    /// A question with buttons, shaped like LSP's <c>window/showMessageRequest</c>: <c>{message, detail?, actions?: [{title}]}</c>.
    /// Returns the action picked (the same object), or null when dismissed. The first action is the default
    /// button. The extension's name is shown with it, so the user knows who asks.
    /// </summary>
    private async Task<JsonNode?> AskAsync(InstalledExtension extension, JsonElement p, CancellationToken cancellationToken)
    {
        var message = String(p, "message") is { Length: > 0 } m ? m : throw new ArgumentException("window/showMessageRequest needs a \"message\".");
        var actions = new List<JsonElement>();
        if (p.TryGetProperty("actions", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var action in list.EnumerateArray())
            {
                if (action.ValueKind != JsonValueKind.Object || String(action, "title") is not { Length: > 0 })
                {
                    throw new ArgumentException("Each action needs a \"title\".");
                }

                actions.Add(action);
            }
        }

        if (actions.Count > MaxActions)
        {
            throw new ArgumentException($"At most {MaxActions} actions.");
        }

        var detail = String(p, "detail") is { Length: > 0 } d ? $"{d}\n\nFrom {extension.DisplayName}." : $"From {extension.DisplayName}.";
        var titles = actions.Count > 0 ? actions.Select(a => String(a, "title")!).ToList() : ["OK"];
        var picked = await _dialogs.ChooseAsync(message, detail, titles, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return picked is { } index && index < actions.Count ? JsonNode.Parse(actions[index].GetRawText()) : null;
    }

    /// <summary>
    /// Shows (or updates) a panel: one of the extension's <c>coder.panels</c> as an editor tab (one per <c>key</c>),
    /// or one of its <c>"type": "panel"</c> views in the side bar. A new tab is shown; an existing one only with
    /// <c>reveal</c>.
    /// </summary>
    /// <summary>One of the extension's own side-bar views, by id.</summary>
    private ExtensionSideBarView OwnView(InstalledExtension extension, string? id) =>
        id is not null && extension.Views.Any(v => v.Id == id) && _workbench.SecondaryViews.FirstOrDefault(v => v.Id == id) is { } view
            ? view
            : throw new ArgumentException($"{id ?? "(none)"} isn't one of {extension.DisplayName}'s views (coder.views).");

    private void ShowPanel(InstalledExtension extension, JsonElement p)
    {
        var panelId = String(p, "panel") ?? throw new ArgumentException("panel/show needs \"panel\" (one of coder.panels, or a panel view).");
        var key = String(p, "key") ?? string.Empty;
        var content = p.TryGetProperty("content", out var c) ? PanelContent.Parse(c) : throw new ArgumentException("panel/show needs \"content\".");
        var reveal = p.TryGetProperty("reveal", out var r) && r.ValueKind == JsonValueKind.True;
        var title = String(p, "title");

        if (extension.Panels.FirstOrDefault(declared => declared.Id == panelId) is { } panel)
        {
            var tab = _workbench.Editors.Tabs.OfType<PanelTabViewModel>().FirstOrDefault(t => t.ExtensionId == extension.Id && t.PanelId == panelId && t.Key == key);
            if (tab is null)
            {
                var id = extension.Id;
                tab = new PanelTabViewModel(id, extension.DisplayName, panelId, key, title ?? panel.Title,
                    e => TargetedNotification?.Invoke(this, (id, "panel/event", new JsonObject { ["panel"] = panelId, ["key"] = key, ["id"] = e.Id, ["type"] = e.Type, ["value"] = e.Value?.DeepClone() })),
                    _ => TargetedNotification?.Invoke(this, (id, "panel/closed", new JsonObject { ["panel"] = panelId, ["key"] = key })));
                tab.Surface.Content = content;
                _workbench.Editors.Show(tab);
                return;
            }

            if (title is not null)
            {
                tab.SetTitle(title);
            }

            tab.Surface.Content = content;
            if (reveal)
            {
                _workbench.Editors.Show(tab);
            }

            return;
        }

        if (extension.Views.Any(v => v.Id == panelId && v.Type == "panel") && _workbench.SecondaryViews.FirstOrDefault(v => v.Id == panelId) is { Panel: { } surface })
        {
            surface.Content = content;
            if (reveal)
            {
                _workbench.ShowSecondaryView(panelId);
            }

            return;
        }

        throw new ArgumentException($"{panelId} isn't one of {extension.DisplayName}'s coder.panels or panel views.");
    }

    private async Task<bool> ClosePanelAsync(InstalledExtension extension, JsonElement p)
    {
        var panelId = String(p, "panel");
        var key = String(p, "key") ?? string.Empty;
        if (_workbench.Editors.Tabs.OfType<PanelTabViewModel>().FirstOrDefault(t => t.ExtensionId == extension.Id && t.PanelId == panelId && t.Key == key) is not { } tab)
        {
            return false;
        }

        await _workbench.Editors.CloseAsync(tab);
        return true;
    }

    private async Task<int> CloseDiffsAsync(Func<DiffTabViewModel, bool> which)
    {
        var tabs = _workbench.Editors.Tabs.OfType<DiffTabViewModel>().Where(t => t.Review is not null && which(t)).ToList();
        foreach (var tab in tabs)
        {
            await _workbench.Editors.CloseAsync(tab); // closing rejects a pending one
        }

        return tabs.Count;
    }

    private JsonObject Diagnostics(string? path)
    {
        var files = new JsonArray();
        foreach (var (file, diagnostics) in _workbench.Languages.AllDiagnostics)
        {
            if (path is not null && !DocumentUri.PathComparer.Equals(file, path))
            {
                continue;
            }

            files.Add(new JsonObject
            {
                ["path"] = file,
                ["diagnostics"] = new JsonArray(diagnostics.Select(d => (JsonNode)new JsonObject
                {
                    ["range"] = Range(d.Range.Start, d.Range.End),
                    ["severity"] = d.Severity.ToString().ToLowerInvariant(),
                    ["message"] = d.Message,
                    ["source"] = d.Source,
                    ["code"] = d.Code,
                }).ToArray()),
            });
        }

        return new JsonObject { ["files"] = files };
    }

    // Notifications -----------------------------------------------------------------------------

    private void TrackActiveEditor()
    {
        if (_tracked is not null)
        {
            _tracked.Editor.SelectionChanged -= OnSelectionChanged;
        }

        _tracked = _workbench.Editors.ActiveEditor;
        if (_tracked is not null)
        {
            _tracked.Editor.SelectionChanged += OnSelectionChanged;
        }

        Notification?.Invoke(this, ("editor/activeChanged", new JsonObject { ["path"] = _tracked?.FilePath }));
        OnSelectionChanged(this, EventArgs.Empty);
    }

    /// <summary>Diagnostics arrive in bursts (a server reports file by file): tell programs once they settle.</summary>
    private async void OnDiagnosticsChanged()
    {
        _diagnosticsDelay?.Cancel();
        var delay = _diagnosticsDelay = new CancellationTokenSource();
        try
        {
            await Task.Delay(DiagnosticsDelay, delay.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Notification?.Invoke(this, ("diagnostics/changed", new JsonObject()));
    }

    /// <summary>Selection changes come with every caret move: tell programs once it settles.</summary>
    private async void OnSelectionChanged(object? sender, EventArgs e)
    {
        _selectionDelay?.Cancel();
        var delay = _selectionDelay = new CancellationTokenSource();
        try
        {
            await Task.Delay(SelectionDelay, delay.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_tracked is { } tab && Notification is not null)
        {
            Notification(this, ("editor/selectionChanged", Selection(tab)));
        }
    }

    // Helpers -----------------------------------------------------------------------------------

    private JsonArray Folders() => _workbench.Explorer.RootPath is { } root ? [root] : [];

    private static JsonObject Selection(EditorTabViewModel tab)
    {
        var selection = tab.Editor.Selection;
        var start = tab.Document.GetPosition(selection.Start);
        var end = tab.Document.GetPosition(selection.End);
        return new JsonObject
        {
            ["path"] = tab.FilePath,
            ["text"] = tab.Editor.SelectedText,
            ["range"] = Range(start, end),
            ["isEmpty"] = selection.IsEmpty,
        };
    }

    private static JsonObject Range(TextPosition start, TextPosition end) => new()
    {
        ["start"] = new JsonObject { ["line"] = start.Line, ["character"] = start.Column },
        ["end"] = new JsonObject { ["line"] = end.Line, ["character"] = end.Column },
    };

    private static TextRange Range(JsonElement range)
    {
        static TextPosition Position(JsonElement p) => new(p.GetProperty("line").GetInt32(), p.GetProperty("character").GetInt32());
        return new TextRange(Position(range.GetProperty("start")), Position(range.GetProperty("end")));
    }

    /// <summary><c>decorations</c> of <c>editor/setDecorations</c>: <c>[{line, text, kind?}]</c>, kind being a diagnostic severity or absent.</summary>
    private static List<LineDecoration> Decorations(JsonElement p)
    {
        if (!p.TryGetProperty("decorations", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException("editor/setDecorations needs \"decorations\" (an array; empty clears the file).");
        }

        if (list.GetArrayLength() > MaxDecorations)
        {
            throw new ArgumentException($"At most {MaxDecorations} decorations per file.");
        }

        var decorations = new List<LineDecoration>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("line", out var line) || !line.TryGetInt32(out var number) || number < 0 || String(item, "text") is not { } text)
            {
                throw new ArgumentException("Each decoration needs a \"line\" (zero-based) and a \"text\".");
            }

            var kind = String(item, "kind") switch
            {
                "error" => DecorationKind.Error,
                "warning" => DecorationKind.Warning,
                "information" => DecorationKind.Information,
                "hint" => DecorationKind.Hint,
                null => DecorationKind.Default,
                var other => throw new ArgumentException($"Unknown decoration kind \"{other}\" (error, warning, information, hint, or none)."),
            };
            decorations.Add(new LineDecoration(number, text, kind));
        }

        return decorations;
    }

    /// <summary><c>program</c> and <c>args</c> of <c>terminal/create</c>: a program run directly, its arguments passed as given.</summary>
    private static (string? Program, IReadOnlyList<string> Arguments) Program(JsonElement p)
    {
        if (String(p, "program") is not { } program)
        {
            return p.ValueKind == JsonValueKind.Object && p.TryGetProperty("args", out _) ? throw new ArgumentException("\"args\" needs a \"program\".") : (null, []);
        }

        if (program.Length == 0 || program.Contains('"', StringComparison.Ordinal))
        {
            throw new ArgumentException("\"program\" must be a program's name or path.");
        }

        if (System.IO.Path.IsPathRooted(program) && !File.Exists(program))
        {
            throw new FileNotFoundException($"{program} doesn't exist.");
        }

        var arguments = new List<string>();
        if (p.TryGetProperty("args", out var args))
        {
            if (args.ValueKind != JsonValueKind.Array || args.EnumerateArray().Any(a => a.ValueKind != JsonValueKind.String))
            {
                throw new ArgumentException("\"args\" must be an array of strings.");
            }

            arguments.AddRange(args.EnumerateArray().Select(a => a.GetString()!));
        }

        return (program, arguments);
    }

    private static string Path(JsonElement p) =>
        String(p, "path") is { Length: > 0 } path && System.IO.Path.IsPathRooted(path)
            ? System.IO.Path.GetFullPath(path)
            : throw new ArgumentException("An absolute \"path\" is needed.");

    private static string? String(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
