using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Coder.App.Controls;
using Coder.App.Mvvm;
using Coder.App.Services;
using Coder.App.Theme;
using Coder.Presentation.Commands;
using Coder.Presentation.Mvvm;
using Coder.Presentation.Workbench;

namespace Coder.App.Workbench;

/// <summary>
/// A bar of view icons. The primary one switches the side bar's views (Explorer, Search, Source Control,
/// Extensions); the secondary one switches the secondary side bar's (Coder Agent and the views extensions
/// add). Both follow the Activity Bar Position setting: upright on the window's edge beside their side bar,
/// lying across its top or bottom, or hidden. The open view's icon is tinted with an accent pill on the edge;
/// clicking it hides its side bar. Icons can be dragged into any order (or moved with Alt+arrows, or from their
/// menu), which is remembered.
/// </summary>
public sealed class ActivityBar : Border
{
    private const double CompactSize = 32; // lying across the side bar: a slim strip, like VS Code's
    private const double CompactTile = 28;
    private const double UprightTile = 36; // a rounded tile centered in the 48px bar
    private const double CompactIcon = 17;
    private const double UprightIcon = 20;
    private const double DragThreshold = 6;

    private readonly StackPanel _items;
    private readonly Dictionary<string, Panel> _byId = [];
    private readonly List<string> _defaultOrder = [];
    private readonly Func<IReadOnlyList<string>> _savedOrder;
    private readonly Action<IReadOnlyList<string>> _saveOrder;
    private readonly List<Border> _indicators = [];
    private readonly List<FlatButton> _buttons = [];
    private readonly List<Border> _badges = [];
    private (bool Horizontal, bool OnRight, bool AtBottom) _placement;

    private ActivityBar(bool isSecondary, Func<IReadOnlyList<string>> savedOrder, Action<IReadOnlyList<string>> saveOrder)
    {
        IsSecondary = isSecondary;
        _savedOrder = savedOrder;
        _saveOrder = saveOrder;
        Background = Palette.Chrome; // part of the shell: no divider line
        _items = new StackPanel { Spacing = Spacing.XS };
        Child = _items;
        AutomationProperties.SetName(this, isSecondary ? "Secondary Activity Bar" : "Activity Bar");
        Place(horizontal: false, onRight: false, atBottom: false);
    }

    /// <summary>The primary bar: the side bar's views, then the command palette.</summary>
    public ActivityBar(WorkbenchViewModel workbench)
        : this(isSecondary: false, () => workbench.Settings.ActivityBarOrder, ids => workbench.SaveActivityBarOrder(false, ids))
    {
        ViewItem(workbench, "explorer", SideBarView.Explorer, Icons.Files, "Explorer (Ctrl+Shift+E)");
        ViewItem(workbench, "search", SideBarView.Search, Icons.Search, "Search (Ctrl+Shift+F)");
        var scm = ViewItem(workbench, "scm", SideBarView.SourceControl, Icons.SourceControl, "Source Control (Ctrl+Shift+G)");
        WithBadge(scm, Badge(workbench.SourceControl, nameof(workbench.SourceControl.ChangeCount), () => workbench.SourceControl.ChangeCount));
        ViewItem(workbench, "debug", SideBarView.RunAndDebug, Icons.RunAndDebug, "Run and Debug (Ctrl+Shift+D)");
        var extensions = ViewItem(workbench, "extensions", SideBarView.Extensions, Icons.Extensions, "Extensions (Ctrl+Shift+X)");
        WithBadge(extensions, Badge(workbench.Extensions, nameof(workbench.Extensions.UpdateCount), () => workbench.Extensions.UpdateCount));
        // The command palette lives on Ctrl+Shift+P and in the title bar (search box, cog menu), not here.

        // Views extensions add to the primary side bar (Solution Explorer), added and removed live.
        void Sync()
        {
            foreach (var id in _byId.Keys.Where(id => id.StartsWith(ExtensionPrefix, StringComparison.Ordinal)
                                                      && workbench.SecondaryViews.All(v => !v.IsPrimary || ExtensionPrefix + v.Id != id)).ToList())
            {
                RemoveItem(id); // its extension was uninstalled
            }

            foreach (var view in workbench.SecondaryViews.Where(v => v.IsPrimary && !_byId.ContainsKey(ExtensionPrefix + v.Id)))
            {
                var id = view.Id;
                AddItem(ExtensionPrefix + id, ExtensionIcon(workbench, view), view.Title, new RelayCommand(() => workbench.TogglePrimaryView(id)),
                    () => workbench.IsSideBarVisible && workbench.ActiveSideBarView == SideBarView.ExtensionView && workbench.ActivePrimaryView == id, workbench);
            }
        }

        workbench.SecondaryViews.CollectionChanged += (_, _) => Sync();
        Sync();
    }

    /// <summary>Primary-bar ids of extension views carry this prefix, so they never clash with Coder's own ("explorer").</summary>
    private const string ExtensionPrefix = "ext:";

    /// <summary>An extension view's icon: its extension's, once loaded (the extensions glyph until then, or without one).</summary>
    private static Panel ExtensionIcon(WorkbenchViewModel workbench, ExtensionSideBarView view)
    {
        var icon = new Panel { Children = { Glyph(Icons.Extensions) } };
        if (workbench.Extensions.IconPathOf(view.ExtensionId) is { } path)
        {
            _ = LoadImageAsync(icon, path);
        }

        return icon;
    }

    /// <summary>The secondary side bar's bar: Coder Agent, then each view an extension adds (added and removed live).</summary>
    public static ActivityBar Secondary(WorkbenchViewModel workbench)
    {
        var bar = new ActivityBar(isSecondary: true, () => workbench.Settings.SecondaryActivityBarOrder, ids => workbench.SaveActivityBarOrder(true, ids));
        bar.AddItem("agent", Glyph(Icons.Sparkle), "Semi Coder Agent", new RelayCommand(() => workbench.ToggleSecondaryView(null)),
            () => workbench.IsSecondarySideBarVisible && workbench.ActiveSecondaryView is null, workbench);

        void Sync()
        {
            foreach (var id in bar._byId.Keys.Where(id => id != "agent" && workbench.SecondaryViews.All(v => v.Id != id || v.IsPrimary)).ToList())
            {
                bar.RemoveItem(id); // its extension was uninstalled
            }

            foreach (var view in workbench.SecondaryViews.Where(v => !v.IsPrimary && !bar._byId.ContainsKey(v.Id)))
            {
                var id = view.Id;
                bar.AddItem(id, ExtensionIcon(workbench, view), view.Title, new RelayCommand(() => workbench.ToggleSecondaryView(id)),
                    () => workbench.IsSecondarySideBarVisible && workbench.ActiveSecondaryView == id, workbench);
            }
        }

        workbench.SecondaryViews.CollectionChanged += (_, _) => Sync();
        Sync();
        return bar;
    }

    /// <summary>True for the secondary side bar's bar.</summary>
    public bool IsSecondary { get; }

    public bool IsHorizontal => _items.Orientation == Orientation.Horizontal;

    /// <summary>The items' ids in their current order (tests).</summary>
    internal IReadOnlyList<string> Order => _items.Children.Select(c => (string)c.Tag!).ToList();

    /// <summary>Upright on the left or right window edge, or lying across the top or bottom of its side bar.</summary>
    public void Place(bool horizontal, bool onRight, bool atBottom)
    {
        _placement = (horizontal, onRight, atBottom);
        _items.Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical;
        _items.Margin = horizontal ? new Thickness(Spacing.S, 0) : new Thickness(0, Spacing.XS);
        _items.Spacing = horizontal ? 2 : Spacing.XS;
        Width = horizontal ? double.NaN : Spacing.ActivityBarWidth;
        Height = horizontal ? CompactSize : double.NaN;
        var size = horizontal ? CompactTile : UprightTile;
        foreach (var button in _buttons)
        {
            button.Width = size;
            button.Height = size;
            if (button.Content is Control glyph)
            {
                glyph.Width = glyph.Height = horizontal ? CompactIcon : UprightIcon;
            }
        }

        // The indicator is a short pill on the bar's outer edge (upright), or along the strip's edge (lying).
        foreach (var indicator in _indicators)
        {
            indicator.Width = horizontal ? 14 : 3;
            indicator.Height = horizontal ? 3 : 16;
            indicator.HorizontalAlignment = horizontal ? HorizontalAlignment.Center : onRight ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            indicator.VerticalAlignment = horizontal ? (atBottom ? VerticalAlignment.Top : VerticalAlignment.Bottom) : VerticalAlignment.Center;
            indicator.Margin = new Thickness(0);
            indicator.CornerRadius = new CornerRadius(2);
        }

        foreach (var badge in _badges)
        {
            badge.Margin = horizontal ? new Thickness(0, 1, 0, 0) : new Thickness(0, 0, 4, 0);
            badge.VerticalAlignment = horizontal ? VerticalAlignment.Top : VerticalAlignment.Bottom; // in a slim strip, up by the corner
            badge.MinWidth = badge.Height = horizontal ? 14 : 16;
        }
    }

    /// <summary>Moves an item to a position (0 = first) and remembers the new order.</summary>
    public void Move(string id, int index)
    {
        if (!_byId.TryGetValue(id, out var item))
        {
            return;
        }

        var from = _items.Children.IndexOf(item);
        index = Math.Clamp(index, 0, _items.Children.Count - 1);
        if (from != index)
        {
            _items.Children.Move(from, index);
            SaveOrder();
        }
    }

    /// <summary>Back to the built-in order (and forget the saved one).</summary>
    public void ResetOrder()
    {
        _saveOrder([]);
        ApplyOrder();
    }

    private Panel ViewItem(WorkbenchViewModel workbench, string id, SideBarView view, Geometry icon, string name) =>
        AddItem(id, Glyph(icon), name, new RelayCommand(() => workbench.ToggleSideBarView(view)),
            () => workbench.IsSideBarVisible && workbench.ActiveSideBarView == view, workbench);

    /// <summary>Adds an item, in its saved place; <paramref name="isActive"/> (watched on <paramref name="watch"/>) lights it up.</summary>
    private Panel AddItem(string id, Control icon, string name, System.Windows.Input.ICommand command, Func<bool>? isActive, INotifyPropertyChanged? watch)
    {
        var button = new FlatButton
        {
            Radius = Spacing.RadiusPanel.TopLeft,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Classes = { "activity" },
            Command = command,
            Content = icon,
        };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        _buttons.Add(button);

        var item = new Panel { Tag = id, Children = { button } };
        if (isActive is not null)
        {
            var indicator = new Border { Background = Palette.Accent, IsHitTestVisible = false };
            _indicators.Add(indicator);
            item.Children.Add(indicator);
            void Update()
            {
                var active = isActive();
                indicator.IsVisible = active;
                button.Classes.Set("active", active);
            }

            Update();
            if (watch is not null)
            {
                watch.PropertyChanged += (_, _) => Update();
            }
        }

        EnableReordering(item, button);
        _byId[id] = item;
        _defaultOrder.Add(id);
        _items.Children.Add(item);
        ApplyOrder();
        Place(_placement.Horizontal, _placement.OnRight, _placement.AtBottom);
        return item;
    }

    private void RemoveItem(string id)
    {
        if (_byId.Remove(id, out var item))
        {
            _items.Children.Remove(item);
            _defaultOrder.Remove(id);
            var button = (FlatButton)item.Children[0];
            _buttons.Remove(button);
            _indicators.RemoveAll(i => i.Parent == item);
        }
    }

    /// <summary>Puts the items in the saved order; ones the order doesn't know (new extensions) keep their place at the end.</summary>
    private void ApplyOrder()
    {
        var saved = _savedOrder().ToList();
        var ordered = _defaultOrder.OrderBy(id => saved.IndexOf(id) is var at && at >= 0 ? at : saved.Count + _defaultOrder.IndexOf(id)).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var item = _byId[ordered[i]];
            var current = _items.Children.IndexOf(item);
            if (current != i)
            {
                _items.Children.Move(current, i);
            }
        }
    }

    private void SaveOrder() => _saveOrder(Order);

    /// <summary>
    /// Dragging an icon moves it among the others as the pointer passes them (a drag past a few pixels never
    /// clicks it); Alt+arrows move the focused icon; its menu moves it or resets the order.
    /// </summary>
    private void EnableReordering(Panel item, FlatButton button)
    {
        Point? pressedAt = null;
        var dragging = false;
        item.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(item).Properties.IsLeftButtonPressed)
            {
                pressedAt = e.GetPosition(_items);
            }
        }, RoutingStrategies.Tunnel);
        item.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (pressedAt is not { } start)
            {
                return;
            }

            var position = e.GetPosition(_items);
            if (!dragging && Math.Abs(position.X - start.X) < DragThreshold && Math.Abs(position.Y - start.Y) < DragThreshold)
            {
                return;
            }

            if (!dragging)
            {
                dragging = true;
                e.Pointer.Capture(item); // takes the press from the button, so releasing doesn't click it
                item.Opacity = 0.6;
                item.Cursor = new Cursor(StandardCursorType.SizeAll);
            }

            var index = IndexAt(position, item);
            var current = _items.Children.IndexOf(item);
            if (index != current)
            {
                _items.Children.Move(current, index);
            }

            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        item.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            pressedAt = null;
            if (dragging)
            {
                dragging = false;
                item.Opacity = 1;
                item.Cursor = null;
                e.Pointer.Capture(null);
                SaveOrder();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        item.PointerCaptureLost += (_, _) =>
        {
            if (dragging)
            {
                dragging = false;
                item.Opacity = 1;
                item.Cursor = null;
                SaveOrder();
            }

            pressedAt = null;
        };

        void Step(int delta) => Move((string)item.Tag!, _items.Children.IndexOf(item) + delta);
        button.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.Alt)
            {
                return;
            }

            var delta = e.Key switch
            {
                Key.Up or Key.Left => -1,
                Key.Down or Key.Right => 1,
                _ => 0,
            };
            if (delta != 0)
            {
                Step(delta);
                Avalonia.Threading.Dispatcher.UIThread.Post(() => button.Focus(NavigationMethod.Tab));
                e.Handled = true;
            }
        };

        var up = new MenuItem { Header = IsHorizontal ? "Move Left" : "Move Up", InputGesture = new KeyGesture(Key.Up, KeyModifiers.Alt) };
        up.Click += (_, _) => Step(-1);
        var down = new MenuItem { Header = IsHorizontal ? "Move Right" : "Move Down", InputGesture = new KeyGesture(Key.Down, KeyModifiers.Alt) };
        down.Click += (_, _) => Step(1);
        var reset = new MenuItem { Header = "Reset Order" };
        reset.Click += (_, _) => ResetOrder();
        var menu = new ContextMenu { ItemsSource = new Control[] { up, down, new Separator(), reset } };
        menu.Opening += (_, _) =>
        {
            var index = _items.Children.IndexOf(item);
            up.Header = IsHorizontal ? "Move Left" : "Move Up";
            down.Header = IsHorizontal ? "Move Right" : "Move Down";
            up.IsEnabled = index > 0;
            down.IsEnabled = index < _items.Children.Count - 1;
        };
        item.ContextMenu = menu;
    }

    /// <summary>Where a dragged item belongs: before the first other item whose middle is past the pointer.</summary>
    private int IndexAt(Point position, Control dragged)
    {
        var index = 0;
        foreach (var child in _items.Children)
        {
            if (child == dragged)
            {
                continue;
            }

            var middle = IsHorizontal ? child.Bounds.Center.X : child.Bounds.Center.Y;
            if ((IsHorizontal ? position.X : position.Y) > middle)
            {
                index++;
            }
        }

        return index;
    }

    private static Icon Glyph(Geometry icon) => new(icon, UprightIcon);

    private static async Task LoadImageAsync(Panel host, string path)
    {
        if (await ExtensionIcons.LoadAsync(path) is { } bitmap)
        {
            host.Children.Clear();
            host.Children.Add(new Image { Source = bitmap, Stretch = Stretch.Uniform });
        }
    }

    /// <summary>A count in a small pill on an item (changed files, extension updates).</summary>
    private static Border Badge(INotifyPropertyChanged source, string property, Func<int> count)
    {
        var text = new TextBlock
        {
            FontSize = 10,
            FontWeight = Typography.Strong,
            Foreground = Palette.TextOnAccent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var badge = new Border
        {
            MinWidth = 16,
            Height = 16,
            Padding = new Thickness(4, 0),
            CornerRadius = new CornerRadius(8),
            Background = Palette.AccentFill,
            BorderBrush = Palette.Chrome, // a ring in the bar's color lifts the badge off the icon
            BorderThickness = new Thickness(1.5),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Child = text,
        };
        void Update()
        {
            var value = count();
            text.Text = value > 999 ? "999+" : value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            badge.IsVisible = value > 0;
        }

        Update();
        source.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == property || string.IsNullOrEmpty(e.PropertyName))
            {
                Update();
            }
        };
        return badge;
    }

    private void WithBadge(Panel item, Border badge)
    {
        _badges.Add(badge);
        item.Children.Add(badge);
        Place(_placement.Horizontal, _placement.OnRight, _placement.AtBottom);
    }
}
