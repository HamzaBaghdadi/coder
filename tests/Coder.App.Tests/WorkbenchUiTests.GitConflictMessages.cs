using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Coder.App.Controls;
using Coder.App.Workbench;
using Coder.Core.Files;
using Coder.Core.Git;
using Coder.Presentation.Workbench;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// A stash pop that conflicts shows a short next step in the warning color (not git's whole output in red),
    /// the conflicted file under Merge Changes, and git's output behind "Show git output".
    /// </summary>
    [AvaloniaFact]
    public async Task A_conflicting_stash_pop_explains_the_next_step_instead_of_a_wall_of_red()
    {
        if (!GitRepository.IsGitInstalled)
        {
            Assert.Skip("git is not installed.");
        }

        var folder = Directory.CreateTempSubdirectory("coder-stash-conflict-").FullName;
        try
        {
            var file = Path.Combine(folder, "environment.ts");
            Git(folder, "init", "-q");
            Git(folder, "config", "user.name", "Test");
            Git(folder, "config", "user.email", "test@example.com");
            File.WriteAllText(file, "export const api = 'one';\n");
            Git(folder, "add", ".");
            Git(folder, "commit", "-q", "-m", "first");
            File.WriteAllText(file, "export const api = 'stashed';\n");
            Git(folder, "stash", "-q");
            File.WriteAllText(file, "export const api = 'committed';\n");
            Git(folder, "commit", "-q", "-am", "second");

            var workbench = new WorkbenchViewModel(new LocalFileSystem(), new NoDialogs(), new MemorySettingsStore());
            var window = new MainWindow(workbench) { Width = 1280, Height = 800 };
            workbench.OpenFolder(folder);
            window.Show();
            workbench.ShowSideBarView(SideBarView.SourceControl);
            var scm = workbench.SourceControl;
            await WaitUntil(() => scm.BranchText.Length > 0);

            var stash = Assert.Single(await scm.ListStashesAsync());
            await scm.ApplyStashAsync(stash, drop: true);
            Dispatcher.UIThread.RunJobs();

            Assert.True(scm.IsMessageWarning);
            Assert.StartsWith("Popping stash left conflicts: environment.ts has changes from both sides", scm.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Unmerged paths", scm.Message, StringComparison.Ordinal);
            Assert.Contains("CONFLICT", scm.MessageDetails, StringComparison.Ordinal);
            await WaitUntil(() => scm.Rows.OfType<Presentation.SourceControl.SourceControlFileRow>().Any(r => r.Change.Kind == GitChangeKind.Conflicted));
            Assert.Single(await scm.ListStashesAsync()); // git keeps the stash when a pop conflicts, as the message says

            var toggle = window.GetVisualDescendants().OfType<FlatButton>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Show git output");
            Assert.True(toggle.IsEffectivelyVisible);
            var details = ((StackPanel)toggle.Parent!).Children[2]; // git's output, folded until asked for
            Assert.False(details.IsVisible);
            toggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(details.IsVisible);
            Assert.Equal("Hide git output", toggle.Content);
            Save(window, "scm-stash-conflict");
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
}
