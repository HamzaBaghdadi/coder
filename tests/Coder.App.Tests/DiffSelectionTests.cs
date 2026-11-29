using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Coder.App.Editor;
using Coder.Presentation.Editors;

namespace Coder.App.Tests;

public sealed class DiffSelectionTests
{
    /// <summary>
    /// Text in a diff can be selected and copied: dragging selects on the side it starts on (the other side's
    /// fillers are skipped), double-click selects a word, Ctrl+A selects all of that side, and the copied text
    /// keeps the file's tabs.
    /// </summary>
    [AvaloniaFact]
    public void Diff_text_can_be_selected_on_either_side()
    {
        var diff = new DiffTabViewModel("a.cs", "Index", "one\ntwo\nthree", "Working Tree", "one\n\tTWO words\n2.5\nthree");
        var view = new DiffView { Diff = diff };
        var window = new Window { Width = 1000, Height = 400, Content = view };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var line = view.Bounds.Height > 0 ? 13.5 * Theme.Typography.LineHeightFactor : 20;

            // Drag on the right side from the first row to the middle of the third.
            var rightText = view.Bounds.Width / 2 + 120;
            window.MouseDown(new Point(rightText - 60, line / 2), MouseButton.Left);
            window.MouseMove(new Point(rightText + 400, line * 2.5));
            window.MouseUp(new Point(rightText + 400, line * 2.5), MouseButton.Left);
            Assert.StartsWith("one", view.SelectedText, StringComparison.Ordinal);
            Assert.Contains("\tTWO words", view.SelectedText, StringComparison.Ordinal); // the tab, not the spaces drawn for it

            // Ctrl+A selects all of that side; the left side's selection skips nothing it has.
            view.Focus();
            window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
            Assert.Equal(string.Join(Environment.NewLine, "one", "\tTWO words", "2.5", "three"), view.SelectedText);

            // Double-click on the left selects a word there.
            window.MouseDown(new Point(120, line * 1.5), MouseButton.Left);
            window.MouseUp(new Point(120, line * 1.5), MouseButton.Left);
            window.MouseDown(new Point(120, line * 1.5), MouseButton.Left);
            window.MouseUp(new Point(120, line * 1.5), MouseButton.Left);
            Assert.Equal("two", view.SelectedText);
        }
        finally
        {
            window.Close();
        }
    }
}
