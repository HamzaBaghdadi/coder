using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Coder.App.Controls;
using Coder.App.Mvvm;
using Coder.App.Theme;
using Coder.Core.Git;
using Coder.Core.Syntax;
using Coder.Presentation.Commands;
using Coder.Presentation.Mvvm;
using Coder.Presentation.SourceControl;

namespace Coder.App.Workbench;

/// <summary>
/// The Source Control side bar view: a commit message box with the Commit button, then the changes
/// grouped as merge conflicts, staged changes and changes. Each file row shows its git letter in the
/// change's color and, on hover, buttons to open, discard and stage or unstage it.
/// </summary>
public sealed class SourceControlView : DockPanel
{
    private const double BadgeHeight = 18;

    private readonly SourceControlViewModel _sourceControl;

    public SourceControlView(SourceControlViewModel sourceControl, CommandRegistry? commands = null)
    {
        _sourceControl = sourceControl;
        Background = Palette.SideBar;

        var message = new TextBox
        {
            MinHeight = 32,
            MaxHeight = 140,
            Padding = new Thickness(Spacing.S, 6),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalContentAlignment = VerticalAlignment.Top,
        }
        .Bind(TextBox.TextProperty, sourceControl, x => x.CommitMessage, Avalonia.Data.BindingMode.TwoWay)
        .Bind(TextBox.PlaceholderTextProperty, sourceControl, x => x.CommitPlaceholder);
        AutomationProperties.SetName(message, "Commit message");
        message.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control)
            {
                _ = sourceControl.CommitAsync();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        var commit = new FlatButton
        {
            Classes = { "primary" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            // Commit, Publish Branch or Sync Changes, whichever the repository needs next.
            Command = new RelayCommand(() => _ = sourceControl.RunPrimaryActionAsync()),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new Icon(Icons.Check, 15).Bind(Icon.DataProperty, sourceControl, x => x.PrimaryAction, action => action switch
                    {
                        SourceControlAction.Publish => Icons.Publish,
                        SourceControlAction.Sync => Icons.Sync,
                        _ => Icons.Check,
                    }),
                    new TextBlock { VerticalAlignment = VerticalAlignment.Center }.Bind(TextBlock.TextProperty, sourceControl, x => x.PrimaryActionText),
                },
            },
        }.Bind(IsEnabledProperty, sourceControl, x => x.IsBusy, busy => !busy);
        sourceControl.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SourceControlViewModel.PrimaryActionText) or "")
            {
                AutomationProperties.SetName(commit, sourceControl.PrimaryActionText);
            }
        };
        AutomationProperties.SetName(commit, sourceControl.PrimaryActionText);

        var error = MessageBlock(sourceControl);

        var changes = new ListBox
        {
            ItemsSource = sourceControl.Rows,
            ItemContainerTheme = AppStyles.ListRowTheme,
            ItemTemplate = Templates.Row<SourceControlRow>(CreateRow),
        };
        AutomationProperties.SetName(changes, "Changes");

        // Screen readers read the list item, so the item (not the row content inside it) carries the name.
        changes.ContainerPrepared += (_, e) => AutomationProperties.SetName(e.Container, e.Container.DataContext switch
        {
            SourceControlFileRow file => $"{file.Change.RelativePath}, {file.Change.Kind}",
            SourceControlGroupRow group => $"{group.Title}, {group.Count}, {(group.IsExpanded ? "expanded" : "collapsed")}",
            _ => string.Empty,
        });
        ScrollViewer.SetHorizontalScrollBarVisibility(changes, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        // Clicking a file shows its changes; the row's Open File button opens the file itself.
        changes.Tapped += async (_, e) =>
        {
            if (e.Source is not Visual source || source.FindAncestorOfType<Button>() is not null)
            {
                return; // a row's own buttons (stage, discard…) do their thing
            }

            switch (source.DataContext)
            {
                case SourceControlFileRow row:
                    await sourceControl.OpenChangesAsync(row);
                    break;
                case SourceControlGroupRow group:
                    ToggleKeepingSelection(group.Group);
                    break;
            }
        };
        changes.OnRowKeyDown(async (_, e) =>
        {
            switch (changes.SelectedItem)
            {
                case SourceControlFileRow row when e.Key == Key.Enter:
                    e.Handled = true;
                    await sourceControl.OpenChangesAsync(row);
                    break;
                case SourceControlGroupRow group when e.Key is Key.Enter or Key.Space
                    || (e.Key == Key.Left && group.IsExpanded) || (e.Key == Key.Right && !group.IsExpanded):
                    e.Handled = true;
                    ToggleKeepingSelection(group.Group);
                    break;
            }
        });

        // Folding rebuilds the rows: put the selection (and keyboard) back on the same header.
        void ToggleKeepingSelection(SourceControlGroup group)
        {
            sourceControl.ToggleGroup(group);
            if (sourceControl.Rows.OfType<SourceControlGroupRow>().FirstOrDefault(r => r.Group == group) is { } header)
            {
                changes.SelectedItem = header;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => changes.ContainerFromItem(header)?.Focus());
            }
        }

        var repositoryContent = new DockPanel
        {
            Children =
            {
                new StackPanel
                {
                    Margin = new Thickness(Spacing.M, 0, Spacing.M, Spacing.S),
                    Spacing = Spacing.S,
                    Children = { message, CommitRow(commit, sourceControl), error },
                }.Dock(Dock.Top),
                ChangesAndHistory(changes, new HistoryView(sourceControl.History), sourceControl.History),
            },
        }.Bind(IsVisibleProperty, sourceControl, x => x.HasRepository);

        var noRepository = EmptyState(Icons.SourceControl, GitRepository.IsGitInstalled
                ? "The open folder is not in a git repository yet."
                : "Git was not found. Install git and restart Semi Coder to use Source Control.")
            .Bind(IsVisibleProperty, sourceControl, x => x.HasRepository, has => !has);
        var initialize = new FlatButton
        {
            Classes = { "primary" },
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(Spacing.L, 6),
            Content = "Initialize Repository",
            Command = new RelayCommand(() => _ = sourceControl.InitializeRepositoryAsync()),
        }.Bind(IsVisibleProperty, sourceControl, x => x.CanInitialize);
        AutomationProperties.SetName(initialize, "Initialize Repository");
        noRepository.Children.Add(initialize);
        noRepository.Children.Add(new TextBlock { Foreground = Palette.Danger, TextWrapping = TextWrapping.Wrap, FontSize = Typography.SmallSize, MaxWidth = 260, TextAlignment = TextAlignment.Center }
            .Bind(TextBlock.TextProperty, sourceControl, x => x.Message)
            .Bind(IsVisibleProperty, sourceControl, x => x.Message, text => text.Length > 0));

        Children.Add(SideBarHeader.Create("Source Control",
            new FlatButton(Icons.Check, "Commit (Ctrl+Enter)") { Command = new RelayCommand(() => _ = sourceControl.CommitAsync()) },
            new FlatButton(Icons.ArrowDown, "Pull") { Command = new RelayCommand(() => _ = sourceControl.PullAsync()) },
            new FlatButton(Icons.ArrowUp, "Push") { Command = new RelayCommand(() => _ = sourceControl.PushAsync()) },
            new FlatButton(Icons.Refresh, "Refresh") { Command = new RelayCommand(() => _ = sourceControl.RefreshAsync()) },
            MoreActions(commands)).Dock(Dock.Top));
        Children.Add(RepositoriesStrip(sourceControl).Dock(Dock.Top));
        Children.Add(new Panel { Children = { repositoryContent, noRepository } });
    }

    /// <summary>
    /// A folder with several repositories: each one as a compact row (name, branch, changes, commits to push and
    /// pull), the one being worked on highlighted. A click switches to it; everything below follows.
    /// </summary>
    private static Control RepositoriesStrip(SourceControlViewModel sourceControl)
    {
        var list = new ItemsControl
        {
            ItemsSource = sourceControl.Repositories,
            ItemTemplate = Templates.Row<RepositoryItem>(item => RepositoryRow(sourceControl, item)),
        };
        var strip = new StackPanel
        {
            Margin = new Thickness(Spacing.S, 0, Spacing.S, Spacing.S),
            Spacing = Spacing.XXS,
            Children =
            {
                new TextBlock
                {
                    Text = "REPOSITORIES",
                    FontSize = Typography.CaptionSize,
                    FontWeight = Typography.Strong,
                    Foreground = Palette.TextSecondary,
                    Margin = new Thickness(Spacing.XS, 0, 0, Spacing.XXS),
                },
                new ScrollViewer { MaxHeight = 6 * 30, Content = list },
            },
        }.Bind(IsVisibleProperty, sourceControl, x => x.HasSeveralRepositories);
        return strip;
    }

    private static Control RepositoryRow(SourceControlViewModel sourceControl, RepositoryItem item)
    {
        TextBlock Small(IBrush brush) => new() { FontSize = Typography.SmallSize, Foreground = brush, VerticalAlignment = VerticalAlignment.Center };

        var changes = new Border
        {
            Background = Palette.Pressed,
            CornerRadius = new CornerRadius(BadgeHeight / 2),
            Padding = new Thickness(6, 0),
            MinWidth = BadgeHeight,
            Height = BadgeHeight,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { FontSize = Typography.CaptionSize, Foreground = Palette.TextPrimary, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                .Bind(TextBlock.TextProperty, item, x => x.Changes, count => count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        }.Bind(IsVisibleProperty, item, x => x.Changes, count => count > 0);
        ToolTip.SetTip(changes, "Changes to commit");

        var sync = Small(Palette.TextSecondary)
            .Bind(TextBlock.TextProperty, item, x => x.Ahead, _ => SyncLabel(item))
            .Bind(IsVisibleProperty, item, x => x.Ahead, _ => item.Ahead + item.Behind > 0);
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(RepositoryItem.Behind))
            {
                sync.Text = SyncLabel(item);
                sync.IsVisible = item.Ahead + item.Behind > 0;
            }
        };
        ToolTip.SetTip(sync, "Commits to push ↑ and to pull ↓");

        var branch = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Icon(Icons.Branch, 12) { Foreground = Palette.TextMuted },
                Small(Palette.TextSecondary).Bind(TextBlock.TextProperty, item, x => x.Branch),
            },
        };

        var accent = new Border { Width = 2, CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 5), Background = Palette.Accent }
            .Bind(IsVisibleProperty, item, x => x.IsSelected);
        var row = new Border
        {
            Height = 28,
            CornerRadius = Spacing.RadiusMedium,
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new DockPanel
            {
                Children =
                {
                    accent.Dock(Dock.Left),
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = Spacing.S, Margin = new Thickness(Spacing.S, 0), Children = { sync, changes } }.Dock(Dock.Right),
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = Spacing.S,
                        Margin = new Thickness(Spacing.S, 0, 0, 0),
                        Children =
                        {
                            new Icon(Icons.SourceControl, 14) { Foreground = Palette.TextSecondary, VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock { Text = item.Name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                            branch,
                        },
                    },
                },
            },
        };
        void Paint(bool hover) => row.Background = item.IsSelected ? Palette.SelectedInactive : hover ? Palette.Hover : Brushes.Transparent;
        Paint(false);
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RepositoryItem.IsSelected))
            {
                Paint(false);
            }
        };
        row.PointerEntered += (_, _) => Paint(true);
        row.PointerExited += (_, _) => Paint(false);
        row.PointerPressed += (_, _) => sourceControl.SelectRepository(item);
        ToolTip.SetTip(row, item.Root);
        AutomationProperties.SetName(row, $"Repository {item.Name}");
        return row;
    }

    private static string SyncLabel(RepositoryItem item) =>
        string.Join(' ', new[] { item.Ahead > 0 ? $"{item.Ahead}↑" : null, item.Behind > 0 ? $"{item.Behind}↓" : null }.Where(s => s is not null));

    /// <summary>
    /// The changes above the GRAPH section, sharing the height (a splitter moves the line between them).
    /// A collapsed graph shrinks to its header at the bottom.
    /// </summary>
    /// <summary>
    /// What happened, said plainly: conflicts in the warning color (they're the next step, not a failure),
    /// failures in red. Git's own output stays out of the way behind "Show git output".
    /// </summary>
    private static Control MessageBlock(SourceControlViewModel sourceControl)
    {
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = Typography.SmallSize }
            .Bind(TextBlock.TextProperty, sourceControl, x => x.Message)
            .Bind(TextBlock.ForegroundProperty, sourceControl, x => x.IsMessageWarning, warning => warning ? Palette.Warning : Palette.Danger);
        var details = new SelectableTextBlock { FontFamily = Typography.Code, FontSize = Typography.CaptionSize, Foreground = Palette.TextSecondary, TextWrapping = TextWrapping.Wrap }
            .Bind(TextBlock.TextProperty, sourceControl, x => x.MessageDetails);
        var detailsBox = new Border
        {
            IsVisible = false,
            Background = Palette.EditorBackground,
            BorderBrush = Palette.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = Spacing.RadiusMedium,
            Padding = new Thickness(Spacing.S),
            Child = new ScrollViewer { MaxHeight = 160, Content = details },
        };
        var toggle = new FlatButton { Content = "Show git output", Padding = new Thickness(4, 1), FontSize = Typography.CaptionSize, HorizontalAlignment = HorizontalAlignment.Left }
            .Bind(IsVisibleProperty, sourceControl, x => x.MessageDetails, d => d.Length > 0);
        toggle.Click += (_, _) =>
        {
            detailsBox.IsVisible = !detailsBox.IsVisible;
            toggle.Content = detailsBox.IsVisible ? "Hide git output" : "Show git output";
        };
        sourceControl.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SourceControlViewModel.MessageDetails))
            {
                detailsBox.IsVisible = false; // a new message starts folded
                toggle.Content = "Show git output";
            }
        };
        AutomationProperties.SetName(toggle, "Show git output");
        return new StackPanel { Spacing = Spacing.XS, Children = { text, toggle, detailsBox } }
            .Bind(IsVisibleProperty, sourceControl, x => x.Message, m => m.Length > 0);
    }

    private static Grid ChangesAndHistory(Control changes, HistoryView history, HistoryViewModel model)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto,*") };
        var splitter = new GridSplitter
        {
            Height = 4,
            Background = Brushes.Transparent,
            ResizeDirection = GridResizeDirection.Rows,
        }.Bind(IsVisibleProperty, model, x => x.IsExpanded);
        Grid.SetRow(changes, 0);
        Grid.SetRow(splitter, 1);
        Grid.SetRow(history, 2);
        grid.Children.AddRange([changes, splitter, history]);

        void Follow()
        {
            // Back to sharing the height evenly: a dragged splitter leaves pixel heights behind.
            grid.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
            grid.RowDefinitions[2].Height = model.IsExpanded ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        }

        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HistoryViewModel.IsExpanded))
            {
                Follow();
            }
        };
        Follow();
        return grid;
    }

    private Control CreateRow(SourceControlRow row) => row switch
    {
        SourceControlGroupRow group => CreateGroupRow(group),
        SourceControlFileRow file => CreateFileRow(file),
        _ => new TextBlock(),
    };

    private Control CreateGroupRow(SourceControlGroupRow group)
    {
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        if (group.Group == SourceControlGroup.Staged)
        {
            actions.Children.Add(SmallButton(Icons.Minus, "Unstage All Changes", () => _sourceControl.UnstageAllAsync()));
        }
        else if (group.Count > 0)
        {
            if (group.Group == SourceControlGroup.Changes)
            {
                actions.Children.Add(SmallButton(Icons.Discard, "Discard All Changes", () => _sourceControl.DiscardAllAsync()));
            }

            actions.Children.Add(SmallButton(Icons.Plus, "Stage All Changes", () => _sourceControl.StageAllAsync()));
        }

        // The chevron folds the group, like VS Code: pointing down when its files show, right when folded.
        var header = new DockPanel
        {
            Margin = new Thickness(Spacing.XS, 0, Spacing.S, 0),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Children =
            {
                CountBadge(group.Count).Dock(Dock.Right),
                actions.Dock(Dock.Right),
                new Icon(group.IsExpanded ? Icons.ChevronDown : Icons.ChevronRight, 14)
                {
                    Foreground = Palette.TextSecondary,
                    Margin = new Thickness(0, 0, Spacing.XS, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                }.Dock(Dock.Left),
                new TextBlock
                {
                    Classes = { "section-title" },
                    Text = SentenceCase(group.Title),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };
        ToolTip.SetTip(header, group.IsExpanded ? "Collapse" : "Expand");
        return header;
    }

    private Control CreateFileRow(SourceControlFileRow row)
    {
        var change = row.Change;
        var color = GitColors.For(change.Kind);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Opacity = 0 };
        if (change.Kind != GitChangeKind.Deleted)
        {
            actions.Children.Add(SmallButton(Icons.GoToFile, $"Open {change.FileName}", () => _sourceControl.OpenAsync(row)));
        }

        if (row.Group == SourceControlGroup.Staged)
        {
            actions.Children.Add(SmallButton(Icons.Minus, $"Unstage {change.FileName}", () => _sourceControl.UnstageAsync(row)));
        }
        else
        {
            if (row.Group == SourceControlGroup.Changes)
            {
                actions.Children.Add(SmallButton(Icons.Discard, $"Discard Changes in {change.FileName}", () => _sourceControl.DiscardAsync(row)));
            }

            actions.Children.Add(SmallButton(Icons.Plus, $"Stage {change.FileName}", () => _sourceControl.StageAsync(row)));
        }

        var name = new TextBlock
        {
            Text = change.FileName,
            Foreground = color,
            VerticalAlignment = VerticalAlignment.Center,
            TextDecorations = change.Kind == GitChangeKind.Deleted ? TextDecorations.Strikethrough : null,
        };
        var folder = new TextBlock
        {
            Text = row.Folder,
            FontSize = Typography.SmallSize,
            Foreground = Palette.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.LeadingCharacterEllipsis,
        };

        var panel = new DockPanel
        {
            Margin = new Thickness(Spacing.L + Spacing.XS, 0, Spacing.S, 0),
            Background = Brushes.Transparent,
            Children =
            {
                new TextBlock
                {
                    Text = change.Letter,
                    Foreground = color,
                    FontWeight = Typography.Strong,
                    Width = 16,
                    TextAlignment = TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                }.Dock(Dock.Right),
                actions.Dock(Dock.Right),
                FileIcons.File(change.Path, margin: new Thickness(0, 0, 6, 0)).Dock(Dock.Left),
                name.Dock(Dock.Left),
                new Border { Width = 6 }.Dock(Dock.Left),
                folder,
            },
        };

        // Row actions appear on hover, like VS Code, so the list stays calm. They are transparent rather
        // than hidden, so keyboard focus and screen readers still reach them.
        panel.PointerEntered += (_, _) => actions.Opacity = 1;
        panel.PointerExited += (_, _) => actions.Opacity = actions.IsKeyboardFocusWithin ? 1 : 0;
        actions.GotFocus += (_, _) => actions.Opacity = 1;
        actions.LostFocus += (_, _) => actions.Opacity = panel.IsPointerOver ? 1 : 0;
        ToolTip.SetTip(panel, change.OriginalPath is null ? change.RelativePath : $"{change.RelativePath} (renamed from {Path.GetFileName(change.OriginalPath)})");
        return panel;
    }

    /// <summary>
    /// The header's "More Actions" button (like VS Code's): pull, push, fetch, sync and checkout, then a Stash
    /// submenu with every way to stash, apply, pop, drop and view stashes. Hidden without a command registry.
    /// </summary>
    private static FlatButton MoreActions(CommandRegistry? commands)
    {
        var button = new FlatButton(Icons.More, "More Actions") { IsVisible = commands is not null };
        if (commands is null)
        {
            return button;
        }

        MenuItem Item(string header, string command)
        {
            var item = new MenuItem { Header = header, Command = commands.ToCommand(command) };
            AutomationProperties.SetName(item, header);
            return item;
        }

        var stash = new MenuItem
        {
            Header = "Stash",
            ItemsSource = new Control[]
            {
                Item("Stash", CommandIds.GitStash),
                Item("Stash (Include Untracked)", CommandIds.GitStashIncludeUntracked),
                Item("Stash Staged", CommandIds.GitStashStaged),
                new Separator(),
                Item("Apply Latest Stash", CommandIds.GitApplyLatestStash),
                Item("Apply Stash…", CommandIds.GitApplyStash),
                new Separator(),
                Item("Pop Latest Stash", CommandIds.GitPopLatestStash),
                Item("Pop Stash…", CommandIds.GitPopStash),
                new Separator(),
                Item("Drop Stash…", CommandIds.GitDropStash),
                Item("Drop All Stashes…", CommandIds.GitDropAllStashes),
                new Separator(),
                Item("View Stash…", CommandIds.GitViewStash),
            },
        };
        AutomationProperties.SetName(stash, "Stash");
        button.ContextMenu = new ContextMenu
        {
            Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedRight,
            ItemsSource = new Control[]
            {
                Item("Pull", CommandIds.GitPull),
                Item("Push", CommandIds.GitPush),
                Item("Fetch", CommandIds.GitFetch),
                Item("Sync", CommandIds.GitSync),
                Item("Checkout to…", CommandIds.GitCheckout),
                new Separator(),
                stash,
            },
        };
        button.Click += (_, _) => button.ContextMenu.Open(button);
        return button;
    }

    private static FlatButton SmallButton(Avalonia.Media.Geometry icon, string name, Func<Task> action) =>
        new(icon, name, 14) { Width = 22, Height = 22, Command = new RelayCommand(() => _ = action()) };

    /// <summary>
    /// The Commit button with an arrow beside it for the other ways to commit (like VS Code's): Commit, and
    /// Commit (Amend), which folds the staged changes into the last commit.
    /// </summary>
    private static Grid CommitRow(FlatButton commit, SourceControlViewModel sourceControl)
    {
        var commitItem = new MenuItem { Header = "Commit" };
        commitItem.Click += (_, _) => _ = sourceControl.CommitAsync();
        var amendItem = new MenuItem { Header = "Commit (Amend)" };
        amendItem.Click += (_, _) => _ = sourceControl.AmendAsync();
        var more = new FlatButton(Icons.ChevronDown, "More Commit Actions", 14)
        {
            Classes = { "primary" },
            Width = 30,
            Height = double.NaN,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0),
            ContextMenu = new ContextMenu { ItemsSource = new Control[] { commitItem, amendItem } },
        }.Bind(IsEnabledProperty, sourceControl, x => x.IsBusy, busy => !busy);
        more.Click += (_, _) => more.ContextMenu?.Open(more);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,2,Auto") };
        Grid.SetColumn(commit, 0);
        Grid.SetColumn(more, 2);
        row.Children.Add(commit);
        row.Children.Add(more);
        return row;
    }

    /// <summary>A quiet empty state: an icon over one line of help text, top-aligned and centered.</summary>
    private static StackPanel EmptyState(Avalonia.Media.Geometry icon, string text) => new()
    {
        Margin = new Thickness(Spacing.L, Spacing.XL),
        Spacing = Spacing.S,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top,
        Children =
        {
            new Icon(icon, 20) { Foreground = Palette.TextSecondary, HorizontalAlignment = HorizontalAlignment.Center },
            new TextBlock
            {
                Classes = { "secondary" },
                Text = text,
                MaxWidth = 260,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                LineHeight = 20,
            },
        },
    };

    /// <summary>"Staged Changes" as a sentence-case header: "Staged changes".</summary>
    private static string SentenceCase(string title) =>
        title.Length == 0 ? title : title[..1] + title[1..].ToLowerInvariant();

    /// <summary>A count as a rounded pill.</summary>
    private static Border CountBadge(int count) => new()
    {
        MinWidth = BadgeHeight,
        Height = BadgeHeight,
        Padding = new Thickness(5, 0),
        Margin = new Thickness(Spacing.XS, 0, 0, 0),
        CornerRadius = new CornerRadius(BadgeHeight / 2),
        Background = Palette.Pressed,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            FontSize = Typography.CaptionSize,
            Foreground = Palette.TextSecondary,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };
}
