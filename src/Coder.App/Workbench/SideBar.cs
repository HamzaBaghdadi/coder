using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Coder.App.Mvvm;
using Coder.App.Theme;
using Coder.Presentation.Workbench;

namespace Coder.App.Workbench;

/// <summary>
/// Hosts the side bar views and shows the active one: Coder's own, and the panel views extensions add here
/// (Solution Explorer). Hidden views keep their state.
/// </summary>
public sealed class SideBar : Border
{
    private readonly WorkbenchViewModel _workbench;
    private readonly Panel _content;
    private readonly Dictionary<string, ExtensionTerminalView> _extensionViews = [];

    public SideBar(WorkbenchViewModel workbench)
    {
        _workbench = workbench;
        Background = Palette.SideBar; // the shell surface: no divider, the inset panels beside it draw the edge
        _content = new Panel
        {
            Children =
            {
                new ExplorerView(workbench).Bind(IsVisibleProperty, workbench, x => x.ActiveSideBarView, view => view == SideBarView.Explorer),
                new SearchView(workbench.Search).Bind(IsVisibleProperty, workbench, x => x.ActiveSideBarView, view => view == SideBarView.Search),
                new SourceControlView(workbench.SourceControl, workbench.Commands).Bind(IsVisibleProperty, workbench, x => x.ActiveSideBarView, view => view == SideBarView.SourceControl),
                new ExtensionsView(workbench.Extensions).Bind(IsVisibleProperty, workbench, x => x.ActiveSideBarView, view => view == SideBarView.Extensions),
                new RunAndDebugView(workbench).Bind(IsVisibleProperty, workbench, x => x.ActiveSideBarView, view => view == SideBarView.RunAndDebug),
            },
        };
        Child = _content;

        workbench.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(WorkbenchViewModel.ActiveSideBarView) or nameof(WorkbenchViewModel.ActivePrimaryView) or nameof(WorkbenchViewModel.IsSideBarVisible))
            {
                SelectExtensionView();
            }
        };
        workbench.SecondaryViews.CollectionChanged += (_, _) => SyncExtensionViews();
        SyncExtensionViews();
    }

    /// <summary>An extension's view here by id, once it exists (tests).</summary>
    internal ExtensionTerminalView? ExtensionView(string id) => _extensionViews.GetValueOrDefault(id);

    private void SyncExtensionViews()
    {
        foreach (var id in _extensionViews.Keys.Where(id => _workbench.SecondaryViews.All(v => v.Id != id || !v.IsPrimary)).ToList())
        {
            _extensionViews[id].Close(); // its extension was uninstalled
            _content.Children.Remove(_extensionViews[id]);
            _extensionViews.Remove(id);
        }

        foreach (var view in _workbench.SecondaryViews.Where(v => v.IsPrimary && !_extensionViews.ContainsKey(v.Id)))
        {
            var control = new ExtensionTerminalView(view, _workbench) { IsVisible = false };
            _extensionViews[view.Id] = control;
            _content.Children.Add(control);
        }

        SelectExtensionView();
    }

    /// <summary>Shows the active extension view; shown for the first time, it runs its command (its program sends the panel).</summary>
    private void SelectExtensionView()
    {
        foreach (var (id, control) in _extensionViews)
        {
            var active = _workbench.ActiveSideBarView == SideBarView.ExtensionView && _workbench.ActivePrimaryView == id;
            control.IsVisible = active;
            if (active && _workbench.IsSideBarVisible)
            {
                control.OnShown();
            }
        }
    }
}
