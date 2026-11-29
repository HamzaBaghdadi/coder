using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Coder.App.Controls;
using Coder.App.Mvvm;
using Coder.App.Theme;
using Coder.Presentation.Commands;
using Coder.Presentation.Debugging;
using Coder.Presentation.Workbench;

namespace Coder.App.Workbench;

/// <summary>
/// The floating debug toolbar over the editors while debugging, as in VS Code: Continue (or Pause while
/// running), Step Over, Step Into, Step Out, Restart and Stop. The steps only work while paused.
/// </summary>
public sealed class DebugToolbar : Border
{
    public DebugToolbar(WorkbenchViewModel workbench)
    {
        var debug = workbench.Debug;
        FlatButton Action(Geometry icon, string name, string command, IBrush? color = null)
        {
            var button = new FlatButton(icon, name, 16);
            if (color is not null)
            {
                ((Icon)button.Content!).Foreground = color;
            }

            button.Click += async (_, _) => await workbench.Commands.ExecuteAsync(command);
            return button;
        }

        var resume = Action(Icons.Continue, "Continue (F5)", CommandIds.ContinueDebugging, Palette.DiagnosticInfo)
            .Bind(IsVisibleProperty, debug, x => x.IsPaused);
        var pause = Action(Icons.Pause, "Pause (F6)", CommandIds.PauseDebugging, Palette.DiagnosticInfo)
            .Bind(IsVisibleProperty, debug, x => x.IsPaused, paused => !paused);
        var steps = new[]
        {
            Action(Icons.StepOver, "Step Over (F10)", CommandIds.StepOver, Palette.DiagnosticInfo),
            Action(Icons.StepInto, "Step Into (F11)", CommandIds.StepInto, Palette.DiagnosticInfo),
            Action(Icons.StepOut, "Step Out (Shift+F11)", CommandIds.StepOut, Palette.DiagnosticInfo),
        };
        foreach (var step in steps)
        {
            step.Bind(IsEnabledProperty, debug, x => x.IsPaused);
        }

        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Spacing.XXS };
        panel.Children.AddRange([resume, pause, .. steps,
            Action(Icons.Restart, "Restart (Ctrl+Shift+F5)", CommandIds.RestartDebugging, Palette.GitAdded),
            Action(Icons.StopSquare, "Stop (Shift+F5)", CommandIds.StopDebugging, Palette.DiagnosticError)]);

        Child = panel;
        Background = Palette.Elevated;
        BorderBrush = Palette.Border;
        BorderThickness = new Thickness(1);
        CornerRadius = Spacing.RadiusMedium;
        Padding = new Thickness(Spacing.XXS);
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(0, Spacing.XS, 0, 0);
        ThemeManager.BindShadow(this, "0 6 18 0");
        this.Bind(IsVisibleProperty, debug, x => x.IsDebugging);
        Avalonia.Automation.AutomationProperties.SetName(this, "Debug toolbar");
    }
}
