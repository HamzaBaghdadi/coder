using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Coder.App.Controls;
using Coder.App.Mvvm;
using Coder.App.Theme;
using Coder.Presentation.Agent;

namespace Coder.App.Workbench.Agent;

/// <summary>
/// The chat history page: saved chats grouped by date (Today, Yesterday, Previous 7 Days…), newest first,
/// filtered by a search box. Clicking a chat opens it; its trash button (shown on hover) deletes it.
/// </summary>
public sealed class AgentHistoryView : DockPanel
{
    public AgentHistoryView(AgentViewModel agent)
    {
        var back = new FlatButton
        {
            Padding = new Thickness(Spacing.S, 3),
            Command = agent.ToggleHistoryCommand,
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children = { new Icon(Icons.ChevronRight, 12) { RenderTransform = new RotateTransform(180) }, new TextBlock { Text = "Back to Chat", FontSize = Typography.SmallSize } },
            },
        };
        AutomationProperties.SetName(back, "Back to Chat");

        var clear = new FlatButton
        {
            Padding = new Thickness(Spacing.S, 3),
            HorizontalAlignment = HorizontalAlignment.Right,
            Command = agent.ClearHistoryCommand,
            Content = new TextBlock { Text = "Clear All", FontSize = Typography.SmallSize, Foreground = Palette.TextSecondary },
        }.Bind(IsVisibleProperty, agent, a => a.HasHistory);
        ToolTip.SetTip(clear, "Delete every chat in this history");

        var search = new TextBox
        {
            PlaceholderText = "Search chats",
            Height = 30,
            VerticalContentAlignment = VerticalAlignment.Center,
        }.Bind(TextBox.TextProperty, agent, a => a.HistoryFilter, Avalonia.Data.BindingMode.TwoWay);
        AutomationProperties.SetName(search, "Search chats");
        search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                agent.IsHistoryOpen = false;
            }
            else if (e.Key == Key.Enter && agent.HistoryRows.FirstOrDefault(r => !r.IsHeader) is { } first)
            {
                e.Handled = true;
                first.OpenCommand?.Execute(null);
            }
        };
        agent.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AgentViewModel.IsHistoryOpen) && agent.IsHistoryOpen)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => search.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
            }
        };

        var list = new ItemsControl
        {
            ItemsSource = agent.HistoryRows,
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Spacing = 1 }),
            ItemTemplate = Templates.Row<ChatHistoryRow>(Row),
        }.Bind(IsVisibleProperty, agent, a => a.HasHistory);

        var empty = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Foreground = Palette.TextMuted,
            FontSize = Typography.SmallSize,
            Margin = new Thickness(0, Spacing.L),
        }
            .Bind(TextBlock.TextProperty, agent, a => a.HistoryFilter, filter => string.IsNullOrWhiteSpace(filter)
                ? "No chats yet. Chats are saved here as you go, so you can come back to them."
                : "No chat matches your search.")
            .Bind(IsVisibleProperty, agent, a => a.HasHistory, has => !has);

        Children.Add(new StackPanel
        {
            Margin = new Thickness(Spacing.M, Spacing.XS, Spacing.M, Spacing.S),
            Spacing = Spacing.S,
            Children =
            {
                new Panel { Children = { back, clear } },
                search,
            },
        }.Dock(Dock.Top));
        Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Margin = new Thickness(Spacing.S, 0, Spacing.S, Spacing.L),
                Children = { list, empty },
            },
        });
    }

    private static Control Row(ChatHistoryRow row)
    {
        if (row.IsHeader)
        {
            return new TextBlock
            {
                Text = row.Label,
                FontSize = Typography.CaptionSize,
                FontWeight = Typography.Strong,
                Foreground = Palette.TextMuted,
                Margin = new Thickness(Spacing.S, Spacing.M, Spacing.S, Spacing.XS),
            };
        }

        var delete = new FlatButton(Icons.Trash, "Delete Chat", 14)
        {
            Command = row.DeleteCommand,
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0,
        };

        var text = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = row.Label,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = Palette.TextPrimary,
                    FontWeight = row.IsCurrent ? Typography.Strong : FontWeight.Normal,
                },
                new TextBlock
                {
                    Text = row.Detail,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FontSize = Typography.CaptionSize,
                    Foreground = Palette.TextMuted,
                },
            },
        };

        var card = new Border
        {
            Classes = { "history-row" },
            Background = row.IsCurrent ? Palette.Selected : Brushes.Transparent,
            CornerRadius = Spacing.RadiusMedium,
            Padding = new Thickness(Spacing.S, 5, Spacing.XS, 5),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new DockPanel { Children = { delete.Dock(Dock.Right), text } },
        };
        AutomationProperties.SetName(card, row.Label);
        ToolTip.SetTip(card, row.Label);
        card.PointerEntered += (_, _) =>
        {
            delete.Opacity = 1;
            if (!row.IsCurrent)
            {
                card.Background = Palette.Hover;
            }
        };
        card.PointerExited += (_, _) =>
        {
            delete.Opacity = 0;
            card.Background = row.IsCurrent ? Palette.Selected : Brushes.Transparent;
        };
        card.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left && !delete.IsPointerOver)
            {
                e.Handled = true;
                row.OpenCommand?.Execute(null);
            }
        };
        return card;
    }
}
