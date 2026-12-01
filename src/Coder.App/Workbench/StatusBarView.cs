using System.Linq.Expressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Coder.App.Controls;
using Coder.App.Mvvm;
using Coder.App.Theme;
using Coder.Presentation.Workbench;

namespace Coder.App.Workbench;

/// <summary>Bottom bar: branch, problem counts and messages on the left; document facts (position, indent, encoding…) on the right.</summary>
public sealed class StatusBarView : Border
{
    public StatusBarView(WorkbenchViewModel workbench)
    {
        var status = workbench.StatusBar;
        Height = Spacing.StatusBarHeight;
        Background = Palette.StatusBar; // part of the shell: no divider, the panels above end with their own edge
        TextElement.SetFontSize(this, Typography.SmallSize);
        TextElement.SetForeground(this, Palette.TextSecondary);

        var languages = workbench.Languages;
        var problems = new FlatButton
        {
            Padding = new Thickness(4, 0),
            Height = 20,
            Chamfer = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Command = workbench.Commands.ToCommand(Presentation.Commands.CommandIds.ShowProblems),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new Icon(Icons.Error, 13),
                    new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) }
                        .Bind(TextBlock.TextProperty, languages, x => x.ErrorCount, count => count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    new Icon(Icons.Warning, 13),
                    new TextBlock { VerticalAlignment = VerticalAlignment.Center }
                        .Bind(TextBlock.TextProperty, languages, x => x.WarningCount, count => count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                },
            },
        };
        Avalonia.Automation.AutomationProperties.SetName(problems, "Problems");
        ToolTip.SetTip(problems, "Problems (Ctrl+Shift+M)");

        // A message takes only the room left between the left items and the facts: one line, cut with "…"
        // (a long error must never push the rest of the bar away); the whole text is in its tooltip.
        var message = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Palette.TextPrimary,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            Margin = new Thickness(Spacing.S, 0, Spacing.L, 0),
        }.Bind(TextBlock.TextProperty, status, x => x.Message, text => OneLine(text));
        status.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(status.Message))
            {
                ToolTip.SetTip(message, string.IsNullOrWhiteSpace(status.Message) ? null : FullTip(status.Message));
            }
        };

        var facts = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Spacing.L,
            Children =
            {
                Blame(workbench.SourceControl.Blame),
                InlineSuggestions(workbench),
                new TextBlock { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, MaxLines = 1 }
                    .Bind(TextBlock.TextProperty, languages, x => x.StatusText, text => OneLine(text))
                    .Bind(ToolTip.TipProperty, languages, x => x.StatusText, text => string.IsNullOrWhiteSpace(text) ? null : FullTip(text)),
                Fact(status, x => x.CursorText),
                Fact(status, x => x.IndentText),
                Fact(status, x => x.EncodingText),
                Fact(status, x => x.LineEndingText),
                Fact(status, x => x.LanguageText),
            },
        }.Bind(IsVisibleProperty, status, x => x.HasEditor);

        Child = new DockPanel
        {
            Margin = new Thickness(Spacing.S, 0),
            Children =
            {
                UpdatePill(workbench).Dock(Dock.Right),
                facts.Dock(Dock.Right),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = Spacing.S, Children = { Branch(workbench), problems } }.Dock(Dock.Left),
                message, // fills what is left, and no more
            },
        };
    }

    /// <summary>The whole text for a tooltip, wrapped (never cut with "…" like the one-line text it explains).</summary>
    internal static TextBlock FullTip(string text) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, MaxWidth = 520 };

    /// <summary>A message on one line: line breaks and runs of spaces become single spaces.</summary>
    internal static string OneLine(string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty : string.Join(' ', text.Split((char[])['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Once a new version is downloaded: "Restart to Update" in the accent color. Nothing before that.</summary>
    private static FlatButton UpdatePill(WorkbenchViewModel workbench)
    {
        var updates = workbench.Updates;
        var button = new FlatButton
        {
            Classes = { "primary" },
            Padding = new Thickness(8, 0),
            Height = 18,
            Margin = new Thickness(Spacing.L, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Command = workbench.Commands.ToCommand(Presentation.Commands.CommandIds.RestartToUpdate),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new Icon(Icons.Refresh, 12) { Foreground = Palette.TextOnAccent },
                    new TextBlock { Text = "Restart to Update", VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.TextOnAccent, FontSize = Typography.CaptionSize, FontWeight = Typography.Strong },
                },
            },
        }.Bind(IsVisibleProperty, updates, x => x.IsReady);
        Avalonia.Automation.AutomationProperties.SetName(button, "Restart to Update");
        ToolTip.SetTip(button, "A new version of Semi Coder is downloaded. Restart to use it now, or it installs when you close Semi Coder.");
        updates.PropertyChanged += (_, _) => ToolTip.SetTip(button, $"Semi Coder {updates.Version} is downloaded. Restart to use it now, or it installs when you close Semi Coder.");
        return button;
    }

    /// <summary>The current branch (with ahead/behind arrows); clicking it opens Source Control.</summary>
    private static FlatButton Branch(WorkbenchViewModel workbench)
    {
        var sourceControl = workbench.SourceControl;
        var button = new FlatButton
        {
            Padding = new Thickness(4, 0),
            Height = 20,
            Chamfer = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Command = workbench.Commands.ToCommand(Presentation.Commands.CommandIds.GitCheckout),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new Icon(Icons.Branch, 13),
                    new TextBlock { VerticalAlignment = VerticalAlignment.Center }.Bind(TextBlock.TextProperty, sourceControl, x => x.BranchText),
                },
            },
        }.Bind(IsVisibleProperty, sourceControl, x => x.BranchText, text => text.Length > 0);
        Avalonia.Automation.AutomationProperties.SetName(button, "Branch");
        ToolTip.SetTip(button, "Switch or create a branch");
        return button;
    }

    /// <summary>Who last changed the caret's line ("You, 2 days ago"); the tooltip has the commit.</summary>
    private static StackPanel Blame(Presentation.SourceControl.BlameViewModel blame)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Background = Brushes.Transparent,
            Children =
            {
                new Icon(Icons.Commit, 13) { VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { VerticalAlignment = VerticalAlignment.Center }.Bind(TextBlock.TextProperty, blame, x => x.StatusText),
            },
        }.Bind(IsVisibleProperty, blame, x => x.StatusText, text => text.Length > 0);
        panel.Bind(ToolTip.TipProperty, blame, x => x.StatusDetail);
        Avalonia.Automation.AutomationProperties.SetName(panel, "Line Blame");
        return panel;
    }

    /// <summary>
    /// Inline suggestions: a sparkle that is bright while on, faint while off, "…" while a request is out
    /// and a warning (with the error in the tooltip) after a failure. Clicking turns them on or off.
    /// </summary>
    private static FlatButton InlineSuggestions(WorkbenchViewModel workbench)
    {
        var suggestions = workbench.InlineSuggestions;
        var button = new FlatButton
        {
            Padding = new Thickness(4, 0),
            Height = 20,
            Chamfer = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Command = workbench.Commands.ToCommand(Presentation.Commands.CommandIds.ToggleInlineSuggestions),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new Icon(Icons.Sparkle, 13) { VerticalAlignment = VerticalAlignment.Center }
                        .Bind(OpacityProperty, suggestions, x => x.Status, status => status == Presentation.Agent.InlineSuggestionStatus.Off ? 0.45 : 1.0)
                        .Bind(IsVisibleProperty, suggestions, x => x.Status, status => status != Presentation.Agent.InlineSuggestionStatus.Failed),
                    new Icon(Icons.Warning, 13) { VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.Warning }
                        .Bind(IsVisibleProperty, suggestions, x => x.Status, status => status == Presentation.Agent.InlineSuggestionStatus.Failed),
                    new TextBlock { VerticalAlignment = VerticalAlignment.Center }
                        .Bind(TextBlock.TextProperty, suggestions, x => x.Status, status => status switch
                        {
                            Presentation.Agent.InlineSuggestionStatus.Loading => "…",
                            Presentation.Agent.InlineSuggestionStatus.Off => "Off",
                            Presentation.Agent.InlineSuggestionStatus.NoModel => "No model",
                            _ => string.Empty,
                        }),
                },
            },
        }.Bind(IsVisibleProperty, suggestions, x => x.IsAvailable);
        button.Bind(ToolTip.TipProperty, suggestions, x => x.StatusTip);
        Avalonia.Automation.AutomationProperties.SetName(button, "Inline Suggestions");
        return button;
    }

    private static TextBlock Fact(StatusBarViewModel status, Expression<Func<StatusBarViewModel, string>> path) =>
        new TextBlock { VerticalAlignment = VerticalAlignment.Center }.Bind(TextBlock.TextProperty, status, path);
}
