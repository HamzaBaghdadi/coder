using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Coder.App.Controls;
using Coder.App.Editor;
using Coder.App.Workbench;
using Coder.Core.Files;
using Coder.Core.Git;
using Coder.Presentation.Editors;
using Coder.Presentation.SourceControl;
using Coder.Presentation.Workbench;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// Hovering the inline blame opens a card like VS Code's: the author, when, the commit's whole message and
    /// its hash; "Show in Graph" opens Source Control with that commit expanded.
    /// </summary>
    [AvaloniaFact]
    public async Task Hovering_the_inline_blame_shows_the_commit_in_a_card()
    {
        if (!GitRepository.IsGitInstalled)
        {
            Assert.Skip("git is not installed.");
        }

        var folder = Directory.CreateTempSubdirectory("coder-blame-card-").FullName;
        try
        {
            var file = Path.Combine(folder, "app.txt");
            Git(folder, "init", "-q");
            Git(folder, "config", "user.name", "Ada Lovelace");
            Git(folder, "config", "user.email", "ada@example.com");
            File.WriteAllText(file, "first line\nsecond line\n");
            Git(folder, "add", ".");
            Git(folder, "commit", "-q", "-m", "Teach the engine to count", "-m", "Bernoulli numbers, step by step.\nWith notes.");

            var workbench = new WorkbenchViewModel(new LocalFileSystem(), new NoDialogs(), new MemorySettingsStore());
            var window = new MainWindow(workbench) { Width = 1280, Height = 800 };
            workbench.OpenFolder(folder);
            window.Show();
            await workbench.OpenFileAsync(file);
            var tab = workbench.Editors.ActiveEditor!;
            tab.Editor.SetCaret(tab.Document.GetLineStart(1));
            Dispatcher.UIThread.RunJobs();
            var editor = window.GetVisualDescendants().OfType<CodeEditor>().First();
            var view = editor.View;
            await WaitUntil(() => view.ShownBlame is not null && view.BlameBounds is not null, () => $"blame: {view.ShownBlame}");

            var area = view.BlameBounds!.Value;
            window.MouseMove(view.TranslatePoint(area.Center, window)!.Value);
            var card = window.GetVisualDescendants().OfType<BlameCard>().Single();
            await WaitUntil(() => card.IsVisible && card.Details is not null, () => "no blame card");

            var details = card.Details!;
            Assert.Equal("Ada Lovelace", details.Author);
            Assert.True(details.IsYou);
            Assert.Contains("Bernoulli numbers, step by step.", details.Message, StringComparison.Ordinal);
            Assert.StartsWith("Teach the engine to count", details.Message, StringComparison.Ordinal);
            Assert.Equal(7, details.ShortHash.Length);
            Assert.False(card.ShowsPicture); // no GitHub remote: initials

            // When the author's picture arrives (GitHub), it takes the initials' place.
            var picture = Path.Combine(folder, "avatar.png");
            SavePng(picture);
            card.SetAvatar(details, new Avalonia.Media.Imaging.Bitmap(picture));
            Assert.True(card.ShowsPicture);
            Save(window, "blame-card");

            var graph = window.GetVisualDescendants().OfType<FlatButton>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Show in Graph");
            graph.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await WaitUntil(() => workbench.IsSideBarVisible && workbench.ActiveSideBarView == SideBarView.SourceControl
                && workbench.SourceControl.History.Rows.OfType<HistoryCommitRow>().Any(r => r.Commit.Hash == details.Hash && r.IsExpanded));
            Assert.False(card.IsVisible);
            window.Close();
        }
        finally
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }

            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A long line gets the horizontal scroll bar as soon as it's shown (it used to wait for a selection).</summary>
    [AvaloniaFact]
    public async Task A_long_line_shows_the_horizontal_scroll_bar_at_once()
    {
        var folder = Directory.CreateTempSubdirectory("coder-hscroll-").FullName;
        try
        {
            var file = Path.Combine(folder, "long.md");
            await File.WriteAllTextAsync(file, "# Title\n\n" + string.Concat(Enumerable.Repeat("A long sentence that keeps going. ", 40)) + "\n", TestContext.Current.CancellationToken);
            var (window, workbench) = CreateWindow();
            window.Show();
            await workbench.OpenFileAsync(file);
            for (var i = 0; i < 5; i++)
            {
                Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame(); // draw, as the screen would
            }

            Dispatcher.UIThread.RunJobs();
            var editor = window.GetVisualDescendants().OfType<CodeEditor>().First();
            Assert.True(editor.Extent.Width > editor.Viewport.Width + 500, $"extent {editor.Extent.Width}, viewport {editor.Viewport.Width}");
            Assert.Contains(editor.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>(), b => b.Orientation == Avalonia.Layout.Orientation.Horizontal && b.IsVisible);
            window.Close();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>VS Code's Ctrl+K S saves every edited file, and Ctrl+K W closes every editor.</summary>
    [AvaloniaFact]
    public async Task Ctrl_K_S_saves_all_and_Ctrl_K_W_closes_all()
    {
        var folder = Directory.CreateTempSubdirectory("coder-save-all-").FullName;
        try
        {
            var a = Path.Combine(folder, "a.txt");
            var b = Path.Combine(folder, "b.txt");
            await File.WriteAllTextAsync(a, "a", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(b, "b", TestContext.Current.CancellationToken);
            var (window, workbench) = CreateWindow();
            window.Show();
            await workbench.OpenFileAsync(a);
            await workbench.OpenFileAsync(b);
            foreach (var tab in workbench.Editors.Tabs.OfType<EditorTabViewModel>())
            {
                tab.Editor.SetCaret(tab.Document.Length);
                tab.Editor.TypeText("!");
            }

            Dispatcher.UIThread.RunJobs();
            window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
            window.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.None);
            await WaitUntil(() => File.ReadAllText(a) == "a!" && File.ReadAllText(b) == "b!");
            Assert.All(workbench.Editors.Tabs.OfType<EditorTabViewModel>(), t => Assert.False(t.IsDirty));
            Assert.Equal("Saved 2 files.", workbench.StatusBar.Message);
            Assert.Equal("b!", workbench.Editors.ActiveEditor!.Document.GetText()); // "s" was the chord's key, not typed

            window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
            window.KeyPressQwerty(PhysicalKey.W, RawInputModifiers.None);
            await WaitUntil(() => workbench.Editors.Tabs.Count == 0);
            window.Close();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
