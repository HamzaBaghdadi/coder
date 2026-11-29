using System.Collections.Specialized;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Coder.App.Controls;
using Coder.App.Mvvm;
using Coder.App.Theme;
using Coder.App.Workbench.Agent;
using Coder.Presentation.Mvvm;
using Coder.Presentation.Workbench;

namespace Coder.App.Workbench;

/// <summary>
/// The side bar on the other side of the editors from the primary one. It holds Coder Agent, the chat (a
/// workbench without the agent, in tests, gets a calm placeholder instead), and the views extensions add
/// (Claude Code); its activity bar (<see cref="Bar"/>) switches between them.
/// </summary>
public sealed class SecondarySideBar : Border
{
    private readonly WorkbenchViewModel _workbench;
    private readonly Border _agentHost = new();
    private readonly Panel _content = new();
    private readonly DockPanel _layout = new();
    private readonly Dictionary<string, ExtensionTerminalView> _views = [];
    private readonly Dictionary<string, (ExtensionSideBarView Source, AgentView View)> _chats = [];

    public SecondarySideBar(WorkbenchViewModel workbench)
    {
        _workbench = workbench;
        Classes.Add("panel"); // an inset, rounded panel on the shell, like the editors
        Bar = ActivityBar.Secondary(workbench);
        _content.Children.Add(_agentHost);
        _layout.Children.Add(_content);
        Child = _layout;

        ShowAgent();
        workbench.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkbenchViewModel.Agent))
            {
                ShowAgent();
            }
            else if (e.PropertyName is nameof(WorkbenchViewModel.ActiveSecondaryView) or nameof(WorkbenchViewModel.IsSecondarySideBarVisible))
            {
                Select();
            }
        };
        workbench.SecondaryViews.CollectionChanged += (_, e) => OnViewsChanged(e);
        OnViewsChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>The chat, when the agent is on.</summary>
    public AgentView? Agent => _agentHost.Child as AgentView;

    /// <summary>An extension's view by id, once it exists (tests).</summary>
    internal ExtensionTerminalView? ExtensionView(string id) => _views.GetValueOrDefault(id);

    /// <summary>An extension's chat view by id, once it exists (tests).</summary>
    internal AgentView? ExtensionChat(string id) => _chats.GetValueOrDefault(id).View;

    private void OnViewsChanged(NotifyCollectionChangedEventArgs e)
    {
        foreach (var id in _views.Keys.Where(id => _workbench.SecondaryViews.All(v => v.Id != id)).ToList())
        {
            _views[id].Close(); // its extension was uninstalled
            _content.Children.Remove(_views[id]);
            _views.Remove(id);
        }

        foreach (var (id, (source, chatView)) in _chats.Where(c => !_workbench.SecondaryViews.Contains(c.Value.Source)).ToList())
        {
            _content.Children.Remove(chatView); // uninstalled, or the view changed (its chat was saved and stopped)
            _chats.Remove(id);
        }

        foreach (var view in _workbench.SecondaryViews.Where(v => !v.IsPrimary && !_views.ContainsKey(v.Id) && !_chats.ContainsKey(v.Id)))
        {
            if (_workbench.AgentChat(view) is { } chat)
            {
                // "type": "agent": Coder's own chat, talking to the extension's agent.
                var chatView = new AgentView(chat, _workbench) { IsVisible = false };
                _chats[view.Id] = (view, chatView);
                _content.Children.Add(chatView);
                continue;
            }

            var control = new ExtensionTerminalView(view, _workbench) { IsVisible = false };
            _views[view.Id] = control;
            _content.Children.Add(control);
        }


        Select();
    }

    /// <summary>Shows the active tab's content; an extension's view shown for the first time starts its terminal.</summary>
    private void Select()
    {
        var active = _workbench.ActiveSecondaryView;
        _agentHost.IsVisible = active is null;
        foreach (var (id, control) in _views)
        {
            control.IsVisible = id == active;
            if (id == active && _workbench.IsSecondarySideBarVisible)
            {
                control.OnShown();
            }
        }

        foreach (var (id, (source, chatView)) in _chats)
        {
            chatView.IsVisible = id == active;
            if (id == active && _workbench.IsSecondarySideBarVisible)
            {
                source.Chat?.Focus();
                _ = source.Chat?.PrepareAgentAsync(); // its models, modes and commands, before the first message
            }
        }


    }

    /// <summary>
    /// The secondary activity bar (Coder Agent and extension views, as icons). The main window places it like the
    /// primary one: on the window's outer edge, or across the top or bottom of this side bar (<see cref="HostBar"/>).
    /// </summary>
    public ActivityBar Bar { get; }

    /// <summary>Docks <see cref="Bar"/> across this side bar's top or bottom (it is removed from wherever it was).</summary>
    public void HostBar(bool atBottom)
    {
        (Bar.Parent as Panel)?.Children.Remove(Bar);
        DockPanel.SetDock(Bar, atBottom ? Dock.Bottom : Dock.Top);
        _layout.Children.Insert(0, Bar);
    }

    private void ShowAgent()
    {
        if (_workbench.Agent is { } agent)
        {
            if (_agentHost.Child is not AgentView)
            {
                _agentHost.Child = new AgentView(agent, _workbench);
            }

            return;
        }

        _agentHost.Child = new DockPanel
        {
            Children =
            {
                SideBarHeader.Create("Secondary side bar").Dock(Dock.Top),
                new StackPanel
                {
                    Spacing = Spacing.S,
                    Margin = new Thickness(Spacing.L, Spacing.XL),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new Icon(Icons.LayoutSecondaryShown, 32) { Foreground = Palette.TextMuted, HorizontalAlignment = HorizontalAlignment.Center },
                        new TextBlock
                        {
                            Text = "Agents and other views will appear here.",
                            Foreground = Palette.TextSecondary,
                            TextWrapping = TextWrapping.Wrap,
                            TextAlignment = TextAlignment.Center,
                        },
                    },
                },
            },
        };
    }
}
