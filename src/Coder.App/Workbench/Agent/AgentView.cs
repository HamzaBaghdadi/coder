using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Coder.App.Controls;
using Coder.App.Mvvm;
using Coder.App.Theme;
using Coder.Presentation.Agent;
using Coder.Presentation.Mvvm;

namespace Coder.App.Workbench.Agent;

/// <summary>
/// Coder Agent in the secondary side bar: the conversation (replies stream in as Markdown, tools show as
/// rows, edits as diffs to accept, commands as cards to approve), and below it the input with its
/// attachments, the model picker and Send / Stop. Files and images can be dropped on it from the
/// explorer, a tab or Windows, and images pasted with Ctrl+V.
/// </summary>
public sealed class AgentView : DockPanel, IPathDropTarget
{
    private const double BottomSnap = 48;

    private readonly AgentViewModel _agent;
    private readonly TextBox _input;
    private readonly ScrollViewer _scroller;
    private readonly Border _dropHint;
    private bool _stickToBottom = true;

    /// <param name="workbench">For the maximize button (the chat fills the window); null leaves it out.</param>
    public AgentView(AgentViewModel agent, Coder.Presentation.Workbench.WorkbenchViewModel? workbench = null)
    {
        _agent = agent;
        Background = Brushes.Transparent; // the secondary side bar panel shows through
        DragDrop.SetAllowDrop(this, true);

        var newChat = new FlatButton(Icons.Plus, "New Chat") { Command = agent.NewChatCommand };
        var history = new FlatButton(Icons.History, "Chat History") { Command = agent.ToggleHistoryCommand, IsVisible = agent.CanKeepHistory }
            .BindClass("active", agent, a => a.IsHistoryOpen);
        var providers = new FlatButton(Icons.Key, "Providers and API Keys") { Command = agent.ToggleProvidersCommand, IsVisible = !agent.IsLockedToAgent }
            .BindClass("active", agent, a => a.IsProvidersOpen);
        var maximize = new FlatButton(Icons.Expand, "Maximize Chat") { IsVisible = workbench is not null };
        if (workbench is not null)
        {
            maximize.Click += (_, _) => workbench.IsSecondarySideBarMaximized = !workbench.IsSecondarySideBarMaximized;
            void UpdateMaximize()
            {
                var on = workbench.IsSecondarySideBarMaximized;
                ((Icon)maximize.Content!).Data = on ? Icons.Collapse : Icons.Expand;
                var name = on ? "Restore Chat" : "Maximize Chat";
                AutomationProperties.SetName(maximize, name);
                ToolTip.SetTip(maximize, name);
            }

            workbench.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Coder.Presentation.Workbench.WorkbenchViewModel.IsSecondarySideBarMaximized))
                {
                    UpdateMaximize();
                }
            };
            UpdateMaximize();
        }

        Children.Add(SideBarHeader.Create(agent.Options.Title, newChat, history, providers, maximize).Dock(Dock.Top));

        _input = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 64,
            MaxHeight = 240,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(Spacing.M, Spacing.M, Spacing.M, Spacing.XS),
            PlaceholderText = $"Ask {agent.Options.Title}… Drop files or paste images",
            Styles = { CommandPaletteView.BorderlessField() }, // the composer card draws the field's edge and focus
        }.Bind(TextBox.TextProperty, agent, x => x.Input, Avalonia.Data.BindingMode.TwoWay);
        AutomationProperties.SetName(_input, $"Message {agent.Options.Title}");
        _input.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);

        _scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new ItemsControl
            {
                ItemsSource = agent.Items,
                Margin = new Thickness(Spacing.M, Spacing.S, Spacing.M, 0),
                // Virtualized: only the messages in view exist as controls. A long chat (a thousand messages and
                // tool calls) built in full took seconds to show and hundreds of MB to keep. Each row carries
                // the gap below it (the panel has no spacing of its own).
                ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
                ItemTemplate = Templates.Row<ChatItem>(item => new Decorator
                {
                    Padding = new Thickness(0, 0, 0, Spacing.M),
                    Child = ChatItemViews.Build(item),
                }),
            },
        }.Bind(IsVisibleProperty, agent, x => x.HasMessages);
        // Following the reply as it streams, until the user scrolls up: then the view stays where they put it,
        // and follows again once they're back at the bottom. The wheel is the clearest sign (the reply grows in
        // the same moments, so extent changes alone can't tell a user's scroll from the reply's).
        _scroller.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (e.Delta.Y > 0)
            {
                _stickToBottom = false;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        _scroller.ScrollChanged += (_, e) =>
        {
            if (e.OffsetDelta.Y < 0 && e.ExtentDelta.Y == 0 && e.ViewportDelta.Y == 0)
            {
                _stickToBottom = false; // dragged the scroll bar up, Page Up…
            }
            else if (e.OffsetDelta.Y > 0 && !_stickToBottom)
            {
                _stickToBottom = _scroller.Offset.Y >= _scroller.Extent.Height - _scroller.Viewport.Height - BottomSnap;
            }

            if ((e.ExtentDelta.Y != 0 || e.ViewportDelta.Y != 0) && _stickToBottom)
            {
                _scroller.ScrollToEnd();
            }
        };
        agent.Items.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add && e.NewItems?[0] is UserMessageItem)
            {
                _stickToBottom = true; // the user's own message always comes into view
            }
        };

        _dropHint = new Border
        {
            Classes = { "drop-hint" },
            IsVisible = false,
            IsHitTestVisible = false,
            Background = Palette.Selected,
            BorderBrush = Palette.Accent,
            BorderThickness = new Thickness(2),
            CornerRadius = Spacing.RadiusLarge,
            Margin = new Thickness(Spacing.S),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = Spacing.S,
                Children =
                {
                    new Icon(Icons.Attach, 28) { Foreground = Palette.Accent, HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock { Text = "Drop to attach to the chat", FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
                },
            },
        };

        // The chat's title above the messages, like VS Code's chat: what this conversation is about.
        var title = new TextBlock
        {
            FontSize = Typography.SmallSize,
            Foreground = Palette.TextSecondary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(Spacing.M, 0, Spacing.M, Spacing.XS),
        }
            .Bind(TextBlock.TextProperty, agent, x => x.ChatTitle)
            .Bind(IsVisibleProperty, agent, x => x.ChatTitle, t => !string.IsNullOrEmpty(t));
        title.Bind(ToolTip.TipProperty, agent, x => x.ChatTitle);

        var chat = new DockPanel
        {
            Children =
            {
                title.Dock(Dock.Top),
                Composer().Dock(Dock.Bottom),
                new Panel { Children = { EmptyState(), _scroller } },
            },
        };
        void UpdatePages() => chat.IsVisible = !agent.IsProvidersOpen && !agent.IsHistoryOpen;
        agent.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AgentViewModel.IsProvidersOpen) or nameof(AgentViewModel.IsHistoryOpen))
            {
                UpdatePages();
            }
        };
        UpdatePages();

        var providersPage = new AgentProvidersView(agent).Bind(IsVisibleProperty, agent, x => x.IsProvidersOpen);
        var historyPage = new AgentHistoryView(agent).Bind(IsVisibleProperty, agent, x => x.IsHistoryOpen);
        Children.Add(new Panel { Children = { chat, providersPage, historyPage, _dropHint } });

        AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => SetPathDragOver(false));
        AddHandler(DragDrop.DropEvent, OnDrop);
        agent.FocusRequested += (_, _) => Dispatcher.UIThread.Post(() => _input.Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>The message box (for tests).</summary>
    internal TextBox Input => _input;

    internal bool IsDropHintVisible => _dropHint.IsVisible;

    private Control Composer()
    {
        var chips = new ItemsControl
        {
            ItemsSource = _agent.Attachments,
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel()),
            ItemTemplate = Templates.Row<AgentAttachment>(a => ChatItemViews.AttachmentChip(a, _agent.RemoveAttachmentCommand)),
            Margin = new Thickness(Spacing.S, Spacing.S, Spacing.S, 0),
        };
        chips.IsVisible = _agent.Attachments.Count > 0;
        _agent.Attachments.CollectionChanged += (_, _) => chips.IsVisible = _agent.Attachments.Count > 0;

        var notice = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = Typography.SmallSize,
            Foreground = Palette.Warning,
            Margin = new Thickness(Spacing.XS, 0, Spacing.XS, Spacing.XS),
        }.Bind(TextBlock.TextProperty, _agent, x => x.Notice)
         .Bind(IsVisibleProperty, _agent, x => x.Notice, text => !string.IsNullOrEmpty(text));

        var attach = new FlatButton(Icons.Attach, "Attach Files…", 15);
        attach.Click += async (_, _) => await PickFilesAsync();

        // The model: a picker of models (Coder Agent), or of the agent's own models (an agent's chat).
        var modelLabel = new TextBlock { FontSize = Typography.SmallSize, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }
            .Bind(TextBlock.TextProperty, _agent, x => x.ModelLabel);
        var chevron = new Icon(Icons.ChevronDown, 12) { Foreground = Palette.TextSecondary };
        var model = new FlatButton
        {
            Padding = new Thickness(6, 2),
            Command = _agent.PickModelCommand,
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { modelLabel, chevron } },
        };
        AutomationProperties.SetName(model, "Pick Model");
        model.Bind(ToolTip.TipProperty, _agent, x => x.ModelLabel, label => $"Model: {label}");
        if (_agent.IsLockedToAgent)
        {
            void UpdatePicker() => chevron.IsVisible = model.IsHitTestVisible = _agent.HasAgentModels; // its models come with its session
            _agent.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AgentViewModel.HasAgentModels))
                {
                    UpdatePicker();
                }
            };
            UpdatePicker();
        }

        // The agent's mode (Ask before edits, Edit automatically, Plan…), when it has modes.
        var mode = new FlatButton
        {
            Padding = new Thickness(6, 2),
            Command = _agent.PickModeCommand,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new TextBlock { FontSize = Typography.SmallSize, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }
                        .Bind(TextBlock.TextProperty, _agent, x => x.ModeLabel),
                    new Icon(Icons.ChevronDown, 12) { Foreground = Palette.TextSecondary },
                },
            },
        }.Bind(IsVisibleProperty, _agent, x => x.HasAgentModes);
        AutomationProperties.SetName(mode, "Pick Mode");
        mode.Bind(ToolTip.TipProperty, _agent, x => x.ModeLabel, label => $"Mode: {label}");

        // Send: a small solid accent square with rounded corners (the primary colors).
        var send = new FlatButton(Icons.Send, "Send (Enter)", 14)
        {
            Classes = { "primary" },
            Command = _agent.SendCommand,
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            Radius = Spacing.RadiusMedium.TopLeft,
        }
            .Bind(IsVisibleProperty, _agent, x => x.IsBusy, busy => !busy)
            .Bind(IsEnabledProperty, _agent, x => x.CanSend);
        var stop = new FlatButton(Icons.Stop, "Stop (Escape)", 14) { Classes = { "secondary" }, Command = _agent.StopCommand, Width = 28, Height = 28, Padding = new Thickness(0) }
            .Bind(IsVisibleProperty, _agent, x => x.IsBusy);
        var usage = new TextBlock { FontSize = Typography.CaptionSize, Foreground = Palette.TextMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, Spacing.S, 0) }
            .Bind(TextBlock.TextProperty, _agent, x => x.Usage)
            .Bind(IsVisibleProperty, _agent, x => x.HasContextUsage, ring => !ring);

        var toolbar = new DockPanel
        {
            Margin = new Thickness(Spacing.S, 0, Spacing.S, Spacing.S),
            Children =
            {
                attach.Dock(Dock.Left),
                new Panel { Children = { send, stop } }.Dock(Dock.Right),
                ContextRing().Dock(Dock.Right),
                usage.Dock(Dock.Right),
                mode.Dock(Dock.Left),
                model,
            },
        };


        // A rounded card; its border turns accent with the focus halo while the text box inside has focus.
        // Both states come from styles (a local BorderBrush would win over them).
        var box = new Border
        {
            Classes = { "composer" },
            Background = Palette.Elevated,
            BorderThickness = new Thickness(1),
            CornerRadius = Spacing.RadiusLarge,
            Styles =
            {
                new Style(x => x.OfType<Border>().Class("composer"))
                {
                    Setters = { new Setter(Border.BorderBrushProperty, Palette.InputBorder) },
                },
                new Style(x => x.OfType<Border>().Class("composer").Class(":focus-within"))
                {
                    Setters = { new Setter(Border.BorderBrushProperty, Palette.Accent) },
                },
            },
            Child = new DockPanel
            {
                Children =
                {
                    chips.Dock(Dock.Top),
                    toolbar.Dock(Dock.Bottom),
                    _input,
                },
            },
        };
        BindFocusHalo(box);


        return new StackPanel
        {
            Margin = new Thickness(Spacing.S, 0, Spacing.S, Spacing.S),
            Children = { notice, SlashPopup(), box },
        };
    }

    /// <summary>
    /// How full the context is, as a ring beside Send that fills clockwise (amber from 80%); its tooltip says the
    /// tokens used of the window, and the cost when the agent reports it.
    /// </summary>
    private Control ContextRing()
    {
        const double size = 16;
        var track = new Avalonia.Controls.Shapes.Ellipse { Width = size, Height = size, Stroke = Palette.Border, StrokeThickness = 2.5 };
        var fill = new Avalonia.Controls.Shapes.Arc { Width = size, Height = size, StartAngle = -90, StrokeThickness = 2.5, Stroke = Palette.Accent, StrokeLineCap = PenLineCap.Round };
        var ring = new Panel
        {
            Width = size,
            Height = size,
            Margin = new Thickness(0, 0, Spacing.S, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent, // the tooltip shows anywhere on it
            Children = { track, fill },
        }.Bind(IsVisibleProperty, _agent, x => x.HasContextUsage);
        AutomationProperties.SetName(ring, "Context Usage");

        void Update()
        {
            fill.SweepAngle = Math.Max(4, _agent.ContextFraction * 360);
            fill.Stroke = _agent.ContextFraction >= 0.8 ? Palette.Warning : Palette.Accent;
            ToolTip.SetTip(ring, _agent.ContextText);
        }

        _agent.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AgentViewModel.ContextFraction) or nameof(AgentViewModel.ContextText))
            {
                Update();
            }
        };
        Update();
        return ring;
    }

    /// <summary>
    /// The command list above the input while a /command is typed: the agent's commands and skills, and the chat's
    /// own. Up and Down move, Tab or Enter take one, Escape closes it; clicking takes one too.
    /// </summary>
    private Control SlashPopup()
    {
        var rows = new StackPanel { Spacing = 1 };
        var scroller = new ScrollViewer { MaxHeight = 260, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = rows };
        var popup = new Border
        {
            Classes = { "slash-popup" },
            Background = Palette.Elevated,
            BorderBrush = Palette.BorderStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = Spacing.RadiusLarge,
            Padding = new Thickness(Spacing.XS),
            Margin = new Thickness(0, 0, 0, Spacing.XS),
            Child = scroller,
        }.Bind(IsVisibleProperty, _agent, x => x.HasSlashSuggestions);

        void Rebuild()
        {
            rows.Children.Clear();
            for (var i = 0; i < _agent.SlashSuggestions.Count; i++)
            {
                var command = _agent.SlashSuggestions[i];
                var index = i;
                var selected = i == _agent.SlashIndex;
                var name = new TextBlock
                {
                    Text = command.Label + (command.Hint is { } hint ? $" {hint}" : string.Empty),
                    FontSize = Typography.SmallSize,
                    FontWeight = Typography.Strong,
                    Foreground = Palette.TextPrimary,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var description = new TextBlock
                {
                    Text = command.Description ?? string.Empty,
                    FontSize = Typography.SmallSize,
                    Foreground = Palette.TextSecondary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(Spacing.S, 0, 0, 0),
                };
                var source = new TextBlock
                {
                    Text = command.Source,
                    FontSize = Typography.CaptionSize,
                    Foreground = Palette.TextMuted,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(Spacing.S, 0, 0, 0),
                };
                var row = new Border
                {
                    Classes = { "slash-row" },
                    Background = selected ? Palette.Selected : Brushes.Transparent,
                    CornerRadius = Spacing.RadiusMedium,
                    Padding = new Thickness(Spacing.S, 4),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Child = new DockPanel { Children = { name.Dock(Dock.Left), source.Dock(Dock.Right), description } },
                };
                ToolTip.SetTip(row, command.Description);
                row.PointerPressed += (_, e) =>
                {
                    e.Handled = true;
                    _agent.SlashIndex = index;
                    _agent.AcceptSlashSuggestion();
                    _input.Focus();
                    _input.CaretIndex = _input.Text?.Length ?? 0;
                };
                rows.Children.Add(row);
                if (selected)
                {
                    Dispatcher.UIThread.Post(() => row.BringIntoView(), DispatcherPriority.Loaded);
                }
            }
        }

        _agent.SlashSuggestions.CollectionChanged += (_, _) => Rebuild();
        _agent.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AgentViewModel.SlashIndex))
            {
                Rebuild();
            }
        };
        return popup;
    }

    /// <summary>
    /// The focus halo (<see cref="Palette.FocusRing"/>) around the composer while focus is inside it. A shadow
    /// takes a color, not a brush, so the style is rebuilt when the theme changes.
    /// </summary>
    private static void BindFocusHalo(Border box)
    {
        Style? halo = null;
        void Apply()
        {
            if (halo is not null)
            {
                box.Styles.Remove(halo);
            }

            var ring = Palette.FocusRing;
            var color = Color.FromArgb((byte)Math.Round(ring.Opacity * ring.Color.A), ring.Color.R, ring.Color.G, ring.Color.B);
            halo = new Style(x => x.OfType<Border>().Class("composer").Class(":focus-within"))
            {
                Setters = { new Setter(Border.BoxShadowProperty, new BoxShadows(new BoxShadow { Spread = 3, Color = color })) },
            };
            box.Styles.Add(halo);
        }

        Apply();
        ThemeManager.Changed += (_, _) => Apply();
    }

    private Control EmptyState() => _agent.IsLockedToAgent ? AgentEmptyState() : ModelEmptyState();

    private static async Task LoadAgentIconAsync(Border frame, string path)
    {
        if (await Services.ExtensionIcons.LoadAsync(path) is { } bitmap)
        {
            frame.Child = new Image { Source = bitmap, Width = 44, Height = 44 };
        }
    }

    /// <summary>An agent's own chat with no messages: what it is, and its recent chats to pick up again.</summary>
    private Control AgentEmptyState()
    {
        var name = _agent.Options.Title;

        // The agent's own icon (its extension's), like the extension's page shows; the sparkle only when it has none.
        var mark = new Border { Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Center, Child = new Icon(Icons.Sparkle, 36) { Foreground = Palette.AccentBright, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        if (_agent.Options.IconPath is { } iconPath)
        {
            _ = LoadAgentIconAsync(mark, iconPath);
        }

        return new StackPanel
        {
            Classes = { "agent-empty" },
            Margin = new Thickness(Spacing.L, Spacing.XL),
            Spacing = Spacing.M,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                mark,
                new TextBlock { Text = name, Classes = { "title" }, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock
                {
                    Text = $"Ask {name} about your code, or ask it to make a change. Before it edits a file or runs a command, it asks you here, and shows each change as a diff.",
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    Foreground = Palette.TextSecondary,
                    LineHeight = 19,
                },
                new TextBlock
                {
                    Text = "Drag files here from the explorer, a tab or Windows, paste an image, or press Ctrl+Alt+L to add the selection.",
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    FontSize = Typography.SmallSize,
                    Foreground = Palette.TextMuted,
                },
                RecentChats(),
            },
        }.Bind(IsVisibleProperty, _agent, x => x.HasMessages, has => !has);
    }

    /// <summary>The last few chats, to pick one up again from the empty chat; "Show all chats" opens the history.</summary>
    private Control RecentChats()
    {
        var recent = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Spacing = 2 }),
            ItemTemplate = Templates.Row<ChatHistoryRow>(row => new FlatButton
            {
                Command = row.OpenCommand,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(Spacing.S, 4),
                Content = new DockPanel
                {
                    Children =
                    {
                        new TextBlock { Text = row.Detail, FontSize = Typography.CaptionSize, Foreground = Palette.TextMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Spacing.S, 0, 0, 0) }.Dock(Dock.Right),
                        new TextBlock { Text = row.Label, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = Typography.SmallSize, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            }),
        };
        var recentTitle = new TextBlock { Text = "Recent chats", FontSize = Typography.CaptionSize, FontWeight = Typography.Strong, Foreground = Palette.TextMuted, Margin = new Thickness(Spacing.S, Spacing.M, 0, 0) };
        var showAll = new FlatButton
        {
            Command = _agent.ToggleHistoryCommand,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(Spacing.S, 3),
            Content = new TextBlock { Text = "Show all chats", FontSize = Typography.SmallSize, Foreground = Palette.Accent },
        };

        void UpdateRecent()
        {
            if (_agent.HasMessages || _agent.IsHistoryOpen)
            {
                return;
            }

            _agent.RefreshHistory();
            var chats = _agent.HistoryRows.Where(r => !r.IsHeader).ToList();
            recent.ItemsSource = chats.Take(5).ToList();
            recentTitle.IsVisible = recent.IsVisible = chats.Count > 0;
            showAll.IsVisible = chats.Count > 5;
        }

        _agent.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AgentViewModel.HasMessages) or nameof(AgentViewModel.IsHistoryOpen))
            {
                UpdateRecent();
            }
        };
        UpdateRecent();

        return new StackPanel { Children = { recentTitle, recent, showAll } };
    }

    private Control ModelEmptyState()
    {
        var ready = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = Typography.SmallSize, Foreground = Palette.TextSecondary, TextAlignment = TextAlignment.Center };
        void UpdateReady()
        {
            var usable = _agent.Providers.Where(p => p.IsReady).Select(p => p.Config.Name).ToList();
            ready.Text = usable.Count == 0
                ? "No provider is ready yet: add an API key for FreeLLMAPI or OpenRouter, or start Ollama."
                : $"Ready: {string.Join(", ", usable)}.";
        }

        _agent.Providers.CollectionChanged += (_, _) => UpdateReady();
        _agent.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AgentViewModel.IsProvidersOpen))
            {
                UpdateReady();
            }
        };
        UpdateReady();

        var setup = new FlatButton
        {
            Classes = { "primary" },
            Content = "Set Up Providers",
            HorizontalAlignment = HorizontalAlignment.Center,
            Command = _agent.ToggleProvidersCommand,
        };
        return new StackPanel
        {
            Classes = { "agent-empty" },
            Margin = new Thickness(Spacing.L, Spacing.XL),
            Spacing = Spacing.M,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Icon(Icons.Sparkle, 36) { Foreground = Palette.AccentBright, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "Semi Coder Agent", Classes = { "title" }, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock
                {
                    Text = "Ask about your code, or ask for a change. The agent reads and searches the open folder; every edit comes to you as a diff to accept, and every command waits for your OK.",
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    Foreground = Palette.TextSecondary,
                    LineHeight = 19,
                },
                new TextBlock
                {
                    Text = "Drag files here from the explorer, a tab or Windows, or paste an image.",
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    FontSize = Typography.SmallSize,
                    Foreground = Palette.TextMuted,
                },
                ready,
                setup,
                RecentChats(),
            },
        }.Bind(IsVisibleProperty, _agent, x => x.HasMessages, has => !has);
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        // The /command list, while it shows, takes the arrows, Tab, Enter and Escape.
        if (_agent.HasSlashSuggestions && e.KeyModifiers == KeyModifiers.None)
        {
            switch (e.Key)
            {
                case Key.Up:
                    e.Handled = true;
                    _agent.SlashIndex--;
                    return;
                case Key.Down:
                    e.Handled = true;
                    _agent.SlashIndex++;
                    return;
                case Key.Tab:
                case Key.Enter:
                    e.Handled = true;
                    _agent.AcceptSlashSuggestion();
                    _input.CaretIndex = _input.Text?.Length ?? 0;
                    return;
                case Key.Escape:
                    e.Handled = true;
                    _agent.DismissSlashSuggestions();
                    return;
            }
        }

        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            if (!_agent.IsBusy)
            {
                _agent.SendCommand.Execute(null);
            }
        }
        else if (e.Key == Key.Escape && _agent.IsBusy)
        {
            e.Handled = true;
            _agent.Stop();
        }
        else if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            _ = PasteAsync();
        }
    }

    /// <summary>Ctrl+V: an image or copied files are attached; text is pasted as usual.</summary>
    private async Task PasteAsync()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        try
        {
            if (await clipboard.TryGetFilesAsync() is { Length: > 0 } files)
            {
                await AttachAsync(files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
                return;
            }

            if (await clipboard.TryGetBitmapAsync() is { } bitmap)
            {
                using (bitmap)
                {
                    _agent.AddImage(_agent.NextPastedImageName(), "image/png", Png(bitmap));
                }

                return;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // An odd clipboard format: fall back to pasting text.
        }

        _input.Paste();
    }

    private async Task PickFilesAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Attach Files to the Chat", AllowMultiple = true });
        await AttachAsync(files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
    }

    // Drag and drop --------------------------------------------------------------------------------

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var data = e.DataTransfer;
        var accepts = data.Contains(DataFormat.File) || data.Contains(DataFormat.Bitmap) || data.Contains(DataFormat.Text);
        e.DragEffects = accepts ? DragDropEffects.Copy : DragDropEffects.None;
        SetPathDragOver(accepts);
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        SetPathDragOver(false);
        e.Handled = true;
        var data = e.DataTransfer;
        try
        {
            if (data.TryGetFiles() is { Length: > 0 } files)
            {
                await AttachAsync(files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList());
            }
            else if (data.TryGetBitmap() is { } bitmap)
            {
                using (bitmap)
                {
                    _agent.AddImage(_agent.NextPastedImageName(), "image/png", Png(bitmap));
                }
            }
            else if (data.TryGetText() is { Length: > 0 } text)
            {
                _agent.InsertText(text);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _agent.Notice = $"Could not attach: {exception.Message}";
        }

        _input.Focus();
    }

    public void SetPathDragOver(bool isOver) => _dropHint.IsVisible = isOver;

    public async Task DropPathsAsync(IReadOnlyList<string> paths)
    {
        SetPathDragOver(false);
        await AttachAsync(paths);
        _input.Focus();
    }

    /// <summary>Attaches paths; images the APIs don't take (BMP, TIFF, icons) are converted to PNG first.</summary>
    private async Task AttachAsync(IReadOnlyList<string> paths)
    {
        var plain = new List<string>();
        foreach (var path in paths)
        {
            if (AgentAttachment.IsConvertibleImage(path) && File.Exists(path))
            {
                try
                {
                    using var bitmap = new Bitmap(path);
                    _agent.AddImage(Path.ChangeExtension(Path.GetFileName(path), ".png"), "image/png", Png(bitmap), path);
                }
                catch (Exception)
                {
                    plain.Add(path); // not an image after all: attached (or refused) as a file
                }
            }
            else
            {
                plain.Add(path);
            }
        }

        if (plain.Count > 0)
        {
            await _agent.AddPathsAsync(plain);
        }
    }

    private static byte[] Png(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream);
        return stream.ToArray();
    }
}
