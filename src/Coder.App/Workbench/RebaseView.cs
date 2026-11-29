using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Coder.App.Controls;
using Coder.App.Mvvm;
using Coder.App.Theme;
using Coder.Core.Git;
using Coder.Presentation.Editors;

namespace Coder.App.Workbench;

/// <summary>
/// The interactive rebase tab: each commit with what happens to it, in the order git applies them.
/// Alt+Up/Down moves the focused commit; P, R, E, S, F and D pick its action, as in GitLens.
/// </summary>
public sealed class RebaseView : Panel
{
    private readonly ContentControl _host = new();
    private RebaseTabViewModel? _tab;

    public RebaseView()
    {
        Background = Palette.EditorBackground;
        Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = _host,
        });
    }

    public RebaseTabViewModel? Tab
    {
        get => _tab;
        set
        {
            if (!ReferenceEquals(_tab, value))
            {
                _tab = value;
                _host.Content = value is null ? null : Build(value);
            }
        }
    }

    private static Control Build(RebaseTabViewModel tab)
    {
        var rows = new ItemsControl
        {
            ItemsSource = tab.Rows,
            ItemTemplate = Templates.Row<RebaseRowViewModel>(row => Row(tab, row)),
        };

        var problem = new TextBlock { Foreground = Palette.Warning, TextWrapping = TextWrapping.Wrap }
            .Bind(TextBlock.TextProperty, tab, x => x.Problem)
            .Bind(IsVisibleProperty, tab, x => x.Problem, text => text is not null);

        var start = new FlatButton { Content = "Start Rebase", Classes = { "primary" }, MinWidth = 130, HorizontalContentAlignment = HorizontalAlignment.Center }
            .Bind(IsEnabledProperty, tab, x => x.Problem, text => text is null);
        start.Click += async (_, _) => await tab.StartAsync();
        var abort = new FlatButton { Content = "Abort", Classes = { "secondary" }, MinWidth = 100, HorizontalContentAlignment = HorizontalAlignment.Center };
        abort.Click += async (_, _) => await tab.AbortAsync();

        return new StackPanel
        {
            MaxWidth = 920,
            Margin = new Thickness(Spacing.XL, Spacing.XL, Spacing.XL, Spacing.XXL),
            Spacing = Spacing.M,
            Children =
            {
                new TextBlock { Text = "Interactive Rebase", FontSize = Typography.HeadingSize, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = tab.Summary, Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap },
                new TextBlock
                {
                    Text = "Commits are applied from top to bottom. Pick keeps a commit, Reword keeps it and edits its message, Edit stops after it "
                        + "so you can change it, Squash melds it into the commit above and keeps both messages, Fixup melds it and keeps only the "
                        + "message above, Drop leaves it out. Alt+Up/Down moves a commit; P, R, E, S, F and D choose its action.",
                    Foreground = Palette.TextMuted,
                    TextWrapping = TextWrapping.Wrap,
                },
                new Border
                {
                    BorderBrush = Palette.Border,
                    BorderThickness = new Thickness(1),
                    CornerRadius = Spacing.RadiusPanel,
                    Padding = new Thickness(Spacing.XS),
                    Child = rows,
                },
                problem,
                new DockPanel
                {
                    Children =
                    {
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = Spacing.S, Children = { abort, start } }.Dock(Dock.Right),
                        new TextBlock { Text = "Closing this tab aborts the rebase.", Foreground = Palette.TextMuted, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            },
        };
    }

    private static Control Row(RebaseTabViewModel tab, RebaseRowViewModel row)
    {
        Control action;
        if (row.IsCommit)
        {
            action = new ComboBox
            {
                ItemsSource = RebaseTabViewModel.Actions,
                Width = 110,
                ItemTemplate = new FuncDataTemplate<RebaseAction>((value, _) => new TextBlock { Text = RebaseTodo.Name(value) }),
            }.Bind(ComboBox.SelectedItemProperty, row, x => x.Action, Avalonia.Data.BindingMode.TwoWay);
            AutomationProperties.SetName(action, $"Action for {row.ShortHash}");
        }
        else
        {
            action = new TextBlock { Text = "kept", Width = 110, Foreground = Palette.TextMuted, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(Spacing.S, 0) };
        }

        var message = new TextBlock
        {
            Text = row.Text,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontFamily = row.IsCommit ? Typography.Ui : Typography.Code,
        };
        void Style()
        {
            message.TextDecorations = row.IsDropped ? TextDecorations.Strikethrough : null;
            message.Foreground = row.IsDropped ? Palette.TextMuted : row.Action is RebaseAction.Squash or RebaseAction.Fixup ? Palette.TextSecondary : Palette.TextPrimary;
        }

        Style();
        row.PropertyChanged += (_, _) => Style();

        var up = new FlatButton(Icons.ArrowUp, "Move Up", 14);
        up.Click += (_, _) => Move(tab, row, -1, up);
        var down = new FlatButton(Icons.ArrowDown, "Move Down", 14);
        down.Click += (_, _) => Move(tab, row, +1, down);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"),
            ColumnSpacing = Spacing.M,
            Children =
            {
                action.Column(0),
                new TextBlock
                {
                    Text = row.ShortHash,
                    FontFamily = Typography.Code,
                    Foreground = Palette.Accent,
                    VerticalAlignment = VerticalAlignment.Center,
                    MinWidth = 64,
                }.Column(1),
                message.Column(2),
                new StackPanel { Orientation = Orientation.Horizontal, Children = { up, down } }.Column(3),
            },
        };

        var container = new Border
        {
            Focusable = true,
            Padding = new Thickness(Spacing.S, Spacing.XS),
            CornerRadius = Spacing.RadiusMedium,
            Background = Brushes.Transparent,
            Child = grid,
            Tag = row,
        };
        AutomationProperties.SetName(container, $"{row.ShortHash} {row.Text}");
        container.PointerEntered += (_, _) => container.Background = Palette.Hover;
        container.PointerExited += (_, _) => container.Background = container.IsFocused ? Palette.SelectedInactive : Brushes.Transparent;
        container.GotFocus += (_, _) => container.Background = Palette.SelectedInactive;
        container.LostFocus += (_, _) => container.Background = Brushes.Transparent;
        container.PointerPressed += (_, _) => container.Focus();
        container.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Up or Key.Down)
            {
                Move(tab, row, e.Key == Key.Up ? -1 : 1, container);
                e.Handled = true;
                return;
            }

            if (e.KeyModifiers != KeyModifiers.None || !row.IsCommit)
            {
                return;
            }

            RebaseAction? chosen = e.Key switch
            {
                Key.P => RebaseAction.Pick,
                Key.R => RebaseAction.Reword,
                Key.E => RebaseAction.Edit,
                Key.S => RebaseAction.Squash,
                Key.F => RebaseAction.Fixup,
                Key.D => RebaseAction.Drop,
                _ => null,
            };
            if (chosen is not null)
            {
                row.Action = chosen;
                e.Handled = true;
            }
        };

        return container;
    }

    /// <summary>Moves the row, then gives its new row focus back, so Alt+Up can be pressed again.</summary>
    private static void Move(RebaseTabViewModel tab, RebaseRowViewModel row, int step, Control from)
    {
        var list = from.FindAncestorOfType<ItemsControl>();
        tab.Move(row, step);
        Dispatcher.UIThread.Post(() =>
        {
            if (list?.ContainerFromItem(row) is { } item)
            {
                item.FindDescendantOfType<Border>()?.Focus();
            }
        }, DispatcherPriority.Loaded);
    }
}
