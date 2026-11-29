using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Coder.App.Mvvm;
using Coder.App.Theme;
using Coder.Presentation.Debugging;

namespace Coder.App.Workbench;

/// <summary>
/// The Debug Console: what the debugged program and the debugger print (errors in red, Coder's own
/// lines muted, evaluations in the accent color), and a line to evaluate expressions while paused.
/// Up and Down walk through earlier expressions.
/// </summary>
public sealed class DebugConsoleView : DockPanel
{
    private readonly List<string> _history = [];
    private int _historyIndex;

    public DebugConsoleView(DebugViewModel debug)
    {
        var list = new ItemsControl
        {
            ItemsSource = debug.Console,
            ItemTemplate = Templates.Row<ConsoleEntry>(entry => new SelectableTextBlock
            {
                Text = entry.Text.TrimEnd('\r', '\n'),
                FontFamily = Typography.Code,
                FontSize = Typography.SmallSize,
                TextWrapping = TextWrapping.Wrap,
                Foreground = entry.Kind switch
                {
                    "stderr" or "error" => Palette.DiagnosticError,
                    "console" or "important" => Palette.TextSecondary,
                    "input" => Palette.TextMuted,
                    "result" => Palette.AccentBright,
                    _ => Palette.TextPrimary,
                },
            }),
        };
        var scroller = new ScrollViewer { Content = list, Padding = new Thickness(Spacing.M, Spacing.S, Spacing.M, 0) };

        // New output scrolls into view.
        debug.ConsoleWritten += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (debug.Console.Count > 0)
            {
                scroller.ScrollToEnd();
            }
        }, DispatcherPriority.Background);

        var input = new TextBox
        {
            PlaceholderText = "Evaluate an expression while paused (Enter)",
            FontFamily = Typography.Code,
            FontSize = Typography.SmallSize,
            Margin = new Thickness(Spacing.S, Spacing.XS, Spacing.S, Spacing.S),
        };
        input.KeyDown += async (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Enter when !string.IsNullOrWhiteSpace(input.Text):
                    var expression = input.Text.Trim();
                    input.Text = string.Empty;
                    _history.Remove(expression);
                    _history.Add(expression);
                    _historyIndex = _history.Count;
                    e.Handled = true;
                    await debug.EvaluateAsync(expression);
                    break;
                case Key.Up when _history.Count > 0:
                    _historyIndex = Math.Max(0, _historyIndex - 1);
                    input.Text = _history[_historyIndex];
                    input.CaretIndex = input.Text.Length;
                    e.Handled = true;
                    break;
                case Key.Down when _history.Count > 0:
                    _historyIndex = Math.Min(_history.Count, _historyIndex + 1);
                    input.Text = _historyIndex < _history.Count ? _history[_historyIndex] : string.Empty;
                    input.CaretIndex = input.Text.Length;
                    e.Handled = true;
                    break;
            }
        };
        Avalonia.Automation.AutomationProperties.SetName(input, "Debug Console input");

        Children.Add(input.Dock(Dock.Bottom));
        Children.Add(scroller);
    }
}
