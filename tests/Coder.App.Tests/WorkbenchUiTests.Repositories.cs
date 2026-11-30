using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Coder.Core.Git;
using Coder.Presentation.SourceControl;
using Coder.Presentation.Workbench;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// A folder holding two repositories: both are listed with their branch and changes, one is worked on at a
    /// time (its own changes), a click switches, and opening a file of the other one switches to it.
    /// </summary>
    [AvaloniaFact]
    public async Task A_folder_with_several_repositories_lists_them_and_switches()
    {
        if (!GitRepository.IsGitInstalled)
        {
            Assert.Skip("git is not installed.");
            return;
        }

        var folder = Directory.CreateTempSubdirectory("coder-repos-").FullName;
        foreach (var name in new[] { "marasim", "marasim-web" })
        {
            var repo = Path.Combine(folder, name);
            Directory.CreateDirectory(repo);
            Git(repo, "init", "-q", "-b", "main");
            Git(repo, "config", "user.email", "test@example.com");
            Git(repo, "config", "user.name", "Test");
            await File.WriteAllTextAsync(Path.Combine(repo, "readme.md"), name, TestContext.Current.CancellationToken);
            Git(repo, "add", ".");
            Git(repo, "commit", "-q", "-m", "start");
        }

        var web = Path.Combine(folder, "marasim-web");
        await File.WriteAllTextAsync(Path.Combine(web, "page.html"), "<p>new</p>", TestContext.Current.CancellationToken); // a change in the second one only
        var (window, workbench) = CreateWindow();
        try
        {
            workbench.OpenFolder(folder);
            window.Show();
            workbench.ShowSideBarView(SideBarView.SourceControl);
            var scm = workbench.SourceControl;
            await WaitUntil(() => scm.Repositories.Count == 2 && scm.HasRepository && scm.Repositories.All(r => r.Branch == "main"), () => string.Join(", ", scm.Repositories.Select(r => $"{r.Name}:{r.Branch}")));

            Assert.True(scm.HasSeveralRepositories);
            Assert.Equal(["marasim", "marasim-web"], scm.Repositories.Select(r => r.Name));
            Assert.Equal("marasim", scm.SelectedRepository!.Name);
            Assert.Equal(1, scm.Repositories[1].Changes);
            Assert.Empty(scm.Rows.OfType<SourceControlFileRow>());
            Dispatcher.UIThread.RunJobs();
            Save(window, "source-control-repositories");

            // A click: the second repository's change shows, and the commit box is for it.
            scm.SelectRepository(scm.Repositories[1]);
            await WaitUntil(() => scm.Rows.OfType<SourceControlFileRow>().Any(r => r.Change.FileName == "page.html"));
            Assert.Equal("marasim-web", scm.SelectedRepository!.Name);
            Dispatcher.UIThread.RunJobs();
            Save(window, "source-control-repositories-switched");

            // Opening a file of the first one switches back to it.
            await workbench.OpenFileAsync(Path.Combine(folder, "marasim", "readme.md"));
            await WaitUntil(() => scm.SelectedRepository?.Name == "marasim" && !scm.Rows.OfType<SourceControlFileRow>().Any());
            Assert.Equal(Path.Combine(folder, "marasim-web"), scm.RepositoryFor(Path.Combine(web, "page.html"))!.Root, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            window.Close();
            DeleteFolder(folder);
        }
    }

    [Theory]
    [InlineData("src/app.ts", true)]
    [InlineData(".git/index", true)]
    [InlineData(".git/objects/ab/cdef", false)]
    [InlineData("web/.git/index", true)] // a nested repository's index
    [InlineData("web/.git/refs/heads/main", true)]
    [InlineData("web/.git/objects/ab/cdef", false)]
    [InlineData("web/.git/index.lock", false)]
    public void File_changes_that_refresh_source_control(string relative, bool relevant) =>
        Assert.Equal(relevant, SourceControlViewModel.IsRelevant(@"C:\work", Path.Combine(@"C:\work", relative.Replace('/', '\\'))));
}
