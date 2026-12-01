using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Coder.App.Controls;
using Coder.App.Mvvm;
using Coder.App.Theme;
using Coder.Core.Debugging;
using Coder.Presentation.Commands;
using Coder.Presentation.Debugging;
using Coder.Presentation.Workbench;

namespace Coder.App.Workbench;

/// <summary>
/// Run and Debug, like VS Code's: a start button (and launch.json) before debugging, then Variables,
/// Watch, Call Stack and Breakpoints, each a section that folds away.
/// </summary>
public sealed class RunAndDebugView : DockPanel
{
    private readonly WorkbenchViewModel _workbench;
    private readonly DebugViewModel _debug;

    public RunAndDebugView(WorkbenchViewModel workbench)
    {
        _workbench = workbench;
        _debug = workbench.Debug;

        var start = new FlatButton(Icons.Play, "Start Debugging (F5)");
        start.Click += async (_, _) => await workbench.Commands.ExecuteAsync(CommandIds.StartDebugging);
        var configure = new FlatButton(Icons.Settings, "Open launch.json");
        configure.Click += async (_, _) => await workbench.Commands.ExecuteAsync(CommandIds.OpenLaunchJson);
        Children.Add(SideBarHeader.Create("Run and Debug", start, configure).Dock(Dock.Top));

        Children.Add(new TextBlock
        {
            Margin = new Thickness(Spacing.M, 0, Spacing.M, Spacing.S),
            Foreground = Palette.TextSecondary,
            FontSize = Typography.SmallSize,
            TextTrimming = TextTrimming.CharacterEllipsis,
        }.Bind(TextBlock.TextProperty, _debug, x => x.Status).Dock(Dock.Top));

        Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Children =
                {
                    Welcome().Bind(IsVisibleProperty, _debug, x => x.IsDebugging, debugging => !debugging),
                    Section("Variables", VariablesList(), isOpen: true).Bind(IsVisibleProperty, _debug, x => x.IsDebugging),
                    Section("Watch", WatchList(), isOpen: true),
                    Section("Call Stack", CallStackList(), isOpen: true).Bind(IsVisibleProperty, _debug, x => x.IsDebugging),
                    Section("Breakpoints", BreakpointsList(), isOpen: true, BreakpointActions()),
                },
            },
        });
    }

    /// <summary>Before debugging: the big button and what it will do.</summary>
    private Control Welcome()
    {
        var run = new FlatButton
        {
            Content = "Run and Debug",
            Classes = { "primary" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        run.Click += async (_, _) => await _workbench.Commands.ExecuteAsync(CommandIds.StartDebugging);
        var json = new FlatButton { Content = "Open launch.json", Classes = { "secondary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        json.Click += async (_, _) => await _workbench.Commands.ExecuteAsync(CommandIds.OpenLaunchJson);

        return new StackPanel
        {
            Margin = new Thickness(Spacing.M, Spacing.S, Spacing.M, Spacing.L),
            Spacing = Spacing.S,
            Children =
            {
                run,
                new TextBlock
                {
                    Text = "Press F5 to debug (Ctrl+F5 runs without debugging). Semi Coder uses the folder's .coder/launch.json when it has one, "
                        + "otherwise the debugger for the open file's language, such as C# for Semi Coder's.",
                    Foreground = Palette.TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                },
                json,
            },
        };
    }

    /// <summary>A folding section: a header row (chevron, title, actions) above its content.</summary>
    private static Control Section(string title, Control content, bool isOpen, params Control[] actions)
    {
        var chevron = new Icon(isOpen ? Icons.ChevronDown : Icons.ChevronRight, 14) { Foreground = Palette.TextSecondary };
        var actionPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Spacing.XXS, IsVisible = false };
        actionPanel.Children.AddRange(actions);
        var header = new DockPanel
        {
            Height = 26,
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Children =
            {
                actionPanel.Dock(Dock.Right),
                chevron.Dock(Dock.Left),
                new TextBlock
                {
                    Text = title.ToUpperInvariant(),
                    FontSize = Typography.CaptionSize,
                    FontWeight = Typography.Strong,
                    Foreground = Palette.TextSecondary,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(Spacing.XS, 0, 0, 0),
                },
            },
            Margin = new Thickness(Spacing.S, 0, Spacing.S, 0),
        };
        AutomationProperties.SetName(header, title);
        content.IsVisible = isOpen;
        header.PointerEntered += (_, _) => actionPanel.IsVisible = actions.Length > 0;
        header.PointerExited += (_, _) => actionPanel.IsVisible = false;
        header.PointerPressed += (_, e) =>
        {
            if (e.Source is Visual source && actionPanel.IsVisualAncestorOf(source))
            {
                return; // an action button, not the header
            }

            content.IsVisible = !content.IsVisible;
            chevron.Data = content.IsVisible ? Icons.ChevronDown : Icons.ChevronRight;
        };

        return new StackPanel { Children = { header, content } };
    }

    // Variables --------------------------------------------------------------------------------------------------

    private Control VariablesList() => new ItemsControl
    {
        ItemsSource = _debug.Variables,
        ItemTemplate = Templates.Row<VariableNode>(node => VariableRow(node, depth: 0)),
        Margin = new Thickness(0, 0, 0, Spacing.S),
    };

    /// <summary>"name: value", with a chevron when it has members (loaded when first opened).</summary>
    private static Control VariableRow(VariableNode node, int depth)
    {
        var chevron = new Icon(Icons.ChevronRight, 12) { Foreground = Palette.TextSecondary, IsVisible = node.HasChildren, Width = 12 };
        var row = new DockPanel
        {
            Height = 22,
            Background = Brushes.Transparent,
            Margin = new Thickness(Spacing.M + depth * 12, 0, Spacing.S, 0),
            Children =
            {
                new Border { Width = 16, Child = chevron }.Dock(Dock.Left),
                new TextBlock
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FontFamily = Typography.Code,
                    FontSize = Typography.SmallSize,
                    Inlines = new Avalonia.Controls.Documents.InlineCollection
                    {
                        new Avalonia.Controls.Documents.Run(node.Name) { Foreground = Palette.KindField },
                        new Avalonia.Controls.Documents.Run(node.Value.Length > 0 ? ": " : string.Empty) { Foreground = Palette.TextSecondary },
                        new Avalonia.Controls.Documents.Run(node.Value) { Foreground = Palette.TextPrimary },
                    },
                },
            },
        };
        ToolTip.SetTip(row, node.Type is { Length: > 0 } type ? $"{node.Name}: {type}\n{node.Value}" : $"{node.Name}\n{node.Value}");

        var children = new ItemsControl
        {
            ItemsSource = node.Children,
            ItemTemplate = Templates.Row<VariableNode>(child => VariableRow(child, depth + 1)),
            IsVisible = node.IsExpanded,
        };
        void Sync()
        {
            children.IsVisible = node.IsExpanded;
            chevron.Data = node.IsExpanded ? Icons.ChevronDown : Icons.ChevronRight;
        }

        // Opened from here or by the view model (the first scope, Locals, opens by itself).
        node.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VariableNode.IsExpanded))
            {
                Sync();
            }
        };
        row.PointerPressed += (_, _) =>
        {
            if (node.HasChildren)
            {
                node.IsExpanded = !node.IsExpanded;
            }
        };
        Sync();
        return new StackPanel { Children = { row, children } };
    }

    // Watch ------------------------------------------------------------------------------------------------------

    private Control WatchList()
    {
        var input = new TextBox
        {
            PlaceholderText = "Add expression to watch",
            Margin = new Thickness(Spacing.M, Spacing.XS, Spacing.M, Spacing.S),
            FontFamily = Typography.Code,
            FontSize = Typography.SmallSize,
        };
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(input.Text))
            {
                _debug.AddWatch(input.Text.Trim());
                input.Text = string.Empty;
                e.Handled = true;
            }
        };

        return new StackPanel
        {
            Children =
            {
                new ItemsControl
                {
                    ItemsSource = _debug.Watches,
                    ItemTemplate = Templates.Row<WatchItem>(WatchRow),
                },
                input,
            },
        };
    }

    private Control WatchRow(WatchItem watch)
    {
        var remove = new FlatButton(Icons.Close, $"Remove {watch.Expression}", 12) { IsVisible = false };
        remove.Click += (_, _) => _debug.RemoveWatch(watch);
        var value = new Avalonia.Controls.Documents.Run { Foreground = Palette.TextPrimary }.Bind(Avalonia.Controls.Documents.Run.TextProperty, watch, x => x.Value);
        var row = new DockPanel
        {
            Height = 22,
            Background = Brushes.Transparent,
            Margin = new Thickness(Spacing.M + 16, 0, Spacing.S, 0),
            Children =
            {
                remove.Dock(Dock.Right),
                new TextBlock
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FontFamily = Typography.Code,
                    FontSize = Typography.SmallSize,
                    Inlines = new Avalonia.Controls.Documents.InlineCollection
                    {
                        new Avalonia.Controls.Documents.Run(watch.Expression) { Foreground = Palette.KindVariable },
                        new Avalonia.Controls.Documents.Run(": ") { Foreground = Palette.TextSecondary },
                        value,
                    },
                },
            },
        };
        row.PointerEntered += (_, _) => remove.IsVisible = true;
        row.PointerExited += (_, _) => remove.IsVisible = false;
        return row;
    }

    // Call stack -------------------------------------------------------------------------------------------------

    private Control CallStackList()
    {
        var list = new ListBox
        {
            ItemsSource = _debug.CallStack,
            Background = Brushes.Transparent,
            Margin = new Thickness(0, 0, 0, Spacing.S),
            ItemTemplate = Templates.Row<CallStackItem>(item => new DockPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = item.Location,
                        Foreground = Palette.TextSecondary,
                        FontSize = Typography.SmallSize,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(Spacing.S, 0, 0, 0),
                    }.Dock(Dock.Right),
                    new TextBlock
                    {
                        Text = item.DisplayName,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = item.Frame.Path is null ? Palette.TextMuted : Palette.TextPrimary,
                    },
                },
            }),
        }.Bind(ListBox.SelectedItemProperty, _debug, x => x.SelectedFrame, Avalonia.Data.BindingMode.TwoWay);
        return list;
    }

    // Breakpoints ------------------------------------------------------------------------------------------------

    private Control[] BreakpointActions()
    {
        var toggleAll = new FlatButton(Icons.Breakpoint, "Toggle Active Breakpoints", 14);
        toggleAll.Click += (_, _) => _debug.Breakpoints.EnableAll(!_debug.BreakpointList.All(b => b.Enabled));
        var removeAll = new FlatButton(Icons.CollapseAll, "Remove All Breakpoints", 14);
        removeAll.Click += (_, _) => _debug.Breakpoints.RemoveAll();
        return [toggleAll, removeAll];
    }

    private Control BreakpointsList()
    {
        var empty = new TextBlock
        {
            Text = "Click left of a line number, or press F9, to add a breakpoint.",
            Foreground = Palette.TextMuted,
            FontSize = Typography.SmallSize,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(Spacing.M + 16, 0, Spacing.M, Spacing.S),
        }.Bind(IsVisibleProperty, _debug, x => x.BreakpointList, list => list.Count == 0);

        return new StackPanel
        {
            Children =
            {
                new ItemsControl { ItemTemplate = Templates.Row<SourceBreakpoint>(BreakpointRow) }
                    .Bind(ItemsControl.ItemsSourceProperty, _debug, x => x.BreakpointList),
                empty,
            },
        };
    }

    private Control BreakpointRow(SourceBreakpoint breakpoint)
    {
        var enabled = new CheckBox { IsChecked = breakpoint.Enabled, MinWidth = 0, Padding = default, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(enabled, $"Enable breakpoint at {Path.GetFileName(breakpoint.Path)}:{breakpoint.Line + 1}");
        enabled.IsCheckedChanged += (_, _) => _debug.Breakpoints.Set(breakpoint with { Enabled = enabled.IsChecked == true });
        var remove = new FlatButton(Icons.Close, "Remove Breakpoint", 12) { IsVisible = false };
        remove.Click += (_, _) => _debug.Breakpoints.Remove(breakpoint.Path, breakpoint.Line);

        var label = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Inlines = new Avalonia.Controls.Documents.InlineCollection
            {
                new Avalonia.Controls.Documents.Run(Path.GetFileName(breakpoint.Path)) { Foreground = Palette.TextPrimary },
                new Avalonia.Controls.Documents.Run($"  {breakpoint.Line + 1}") { Foreground = Palette.TextSecondary },
            },
        };
        if (breakpoint.Condition is { Length: > 0 } condition)
        {
            label.Inlines!.Add(new Avalonia.Controls.Documents.Run($"  when {condition}") { Foreground = Palette.TextMuted });
        }

        var row = new DockPanel
        {
            Height = 24,
            Background = Brushes.Transparent,
            Margin = new Thickness(Spacing.M, 0, Spacing.S, 0),
            Children = { enabled.Dock(Dock.Left), remove.Dock(Dock.Right), label },
        };
        ToolTip.SetTip(row, $"{breakpoint.Path}:{breakpoint.Line + 1}");
        row.PointerEntered += (_, _) => remove.IsVisible = true;
        row.PointerExited += (_, _) => remove.IsVisible = false;
        row.PointerPressed += async (_, e) =>
        {
            if (e.Source is Visual source && (enabled.IsVisualAncestorOf(source) || remove.IsVisualAncestorOf(source) || ReferenceEquals(source, enabled) || ReferenceEquals(source, remove)))
            {
                return;
            }

            var at = new Coder.Core.Text.TextPosition(breakpoint.Line, 0);
            await _workbench.RevealAsync(breakpoint.Path, new Coder.Core.Lsp.TextRange(at, at));
        };
        return row;
    }
}
