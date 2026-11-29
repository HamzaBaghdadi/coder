using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Coder.App.Workbench;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// A long, multi-line message (an inline-suggestions error listing every model it tried) stays on one line,
    /// cut with "…" between the left items and the facts, which stay where they are; the full text is in the tooltip.
    /// </summary>
    [AvaloniaFact]
    public async Task A_long_status_message_is_cut_and_leaves_the_rest_of_the_bar_alone()
    {
        var (window, workbench) = CreateWindow();
        window.Show();
        await workbench.OpenFileAsync(Path.Combine(RepositoryRoot, "README.md"));
        Dispatcher.UIThread.RunJobs();
        var bar = window.GetVisualDescendants().OfType<StatusBarView>().Single();
        var height = bar.Bounds.Height;
        TextBlock Fact(string text) => bar.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == text);
        var language = Fact(workbench.StatusBar.LanguageText);
        var before = language.TranslatePoint(default, window)!.Value;

        var error = "Inline suggestions: FreeLLMAPI: All models exhausted: 1 route checked (1 rate-limited or on cooldown).\n"
                    + string.Concat(Enumerable.Repeat("Add more API keys or wait for rate limits to reset. 5 models skipped: no key configured for their platform. ", 12));
        workbench.StatusBar.Message = error;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(height, bar.Bounds.Height, 1);
        var language2 = Fact(workbench.StatusBar.LanguageText);
        Assert.Equal(before, language2.TranslatePoint(default, window)!.Value);
        Assert.True(language2.Bounds.Width > 0, "the facts are still shown");
        var message = bar.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text?.StartsWith("Inline suggestions:", StringComparison.Ordinal) == true);
        Assert.DoesNotContain('\n', message.Text!);
        var tip = Assert.IsType<TextBlock>(ToolTip.GetTip(message)); // the whole message, wrapped, never cut with "…"
        Assert.Equal(error, tip.Text);
        Assert.Equal(TextWrapping.Wrap, tip.TextWrapping);
        Assert.Equal(TextTrimming.None, tip.TextTrimming);
        var right = message.TranslatePoint(new Point(message.Bounds.Width, 0), window)!.Value.X;
        Assert.True(right <= language2.TranslatePoint(default, window)!.Value.X, "the message ends before the facts begin");
        Save(window, "status-bar-long-message");
    }
}
