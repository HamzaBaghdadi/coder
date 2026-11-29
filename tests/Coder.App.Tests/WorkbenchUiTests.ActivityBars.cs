using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Coder.App.Workbench;
using Coder.Core.Files;
using Coder.Presentation.Workbench;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// The secondary side bar has its own activity bar of icons (Coder Agent first), placed by the same setting
    /// as the primary one; its icons toggle the side bar. Icons in both bars can be dragged into a new order
    /// (a drag never clicks), which is remembered by the next window; Alt+arrows and "Reset Order" work too.
    /// </summary>
    [AvaloniaFact]
    public void Activity_bars_follow_the_position_setting_and_can_be_reordered()
    {
        var settings = new MemorySettingsStore();
        var workbench = new WorkbenchViewModel(new LocalFileSystem(), new NoDialogs(), settings);
        var window = new MainWindow(workbench) { Width = 1280, Height = 800 };
        workbench.OpenFolder(RepositoryRoot);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var bars = window.GetVisualDescendants().OfType<ActivityBar>().ToList();
            var primary = bars.Single(b => !b.IsSecondary);
            var secondaryBar = bars.Single(b => b.IsSecondary);
            var secondary = window.GetVisualDescendants().OfType<SecondarySideBar>().Single();
            double X(Visual v) => v.TranslatePoint(default, window)!.Value.X;

            // On the outer edge opposite the primary bar; clicking Coder Agent opens the side bar, again closes it.
            Assert.Equal(["agent"], secondaryBar.Order);
            Assert.True(X(secondaryBar) > X(primary));
            Button(window, "Coder Agent").Command!.Execute(null);
            Assert.True(workbench.IsSecondarySideBarVisible);
            Dispatcher.UIThread.RunJobs();
            Assert.True(X(secondaryBar) > X(secondary), "the bar sits outside its side bar");
            Save(window, "activity-bars");
            Button(window, "Coder Agent").Command!.Execute(null);
            Assert.False(workbench.IsSecondarySideBarVisible);

            // "Top": across the top of the secondary side bar, inside it.
            workbench.IsSecondarySideBarVisible = true;
            workbench.ActivityBarLocation = "top";
            Dispatcher.UIThread.RunJobs();
            Assert.True(secondaryBar.IsHorizontal);
            Assert.Contains(secondaryBar, secondary.GetVisualDescendants());
            workbench.ActivityBarLocation = "side";
            Dispatcher.UIThread.RunJobs();

            // Dragging Explorer below Search reorders them, without opening or closing anything.
            Assert.Equal(["explorer", "search", "scm", "extensions", "commandPalette"], primary.Order);
            var sideBarVisible = workbench.IsSideBarVisible;
            var explorer = Button(window, "Explorer (Ctrl+Shift+E)");
            var search = Button(window, "Search (Ctrl+Shift+F)");
            Point Center(Avalonia.Controls.Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), window)!.Value;
            var from = Center(explorer);
            var to = Center(search) + new Point(0, search.Bounds.Height / 2 + 2);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(from + new Point(0, 10));
            window.MouseMove(to);
            window.MouseUp(to, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(["search", "explorer", "scm", "extensions", "commandPalette"], primary.Order);
            Assert.Equal(sideBarVisible, workbench.IsSideBarVisible); // the drag didn't click Explorer
            Assert.Equal(["search", "explorer", "scm", "extensions", "commandPalette"], workbench.Settings.ActivityBarOrder);

            // Alt+Down moves the focused icon; a new window keeps the order; Reset Order puts it back.
            search.Focus();
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Alt);
            Assert.Equal(["explorer", "search", "scm", "extensions", "commandPalette"], primary.Order);
            primary.Move("extensions", 0);
            var again = new MainWindow(workbench) { Width = 1280, Height = 800 };
            Assert.Equal("extensions", again.GetLogicalDescendants().OfType<ActivityBar>().Single(b => !b.IsSecondary).Order[0]);
            primary.ResetOrder();
            Assert.Equal(["explorer", "search", "scm", "extensions", "commandPalette"], primary.Order);
            Assert.Empty(workbench.Settings.ActivityBarOrder);
        }
        finally
        {
            workbench.IsSecondarySideBarVisible = false;
            workbench.ActivityBarLocation = "side";
            window.Close();
        }
    }
}
