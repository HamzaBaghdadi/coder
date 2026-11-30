using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Coder.App.Services;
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
    /// Two staged images with the same name in different folders (every extension's "icon.png") each show
    /// their own picture: git's copies keep the folder, and an image opened again is read again.
    /// </summary>
    [AvaloniaFact]
    public async Task Staged_images_with_the_same_name_show_their_own_picture()
    {
        if (!GitRepository.IsGitInstalled)
        {
            Assert.Skip("git is not installed.");
            return;
        }

        var folder = Directory.CreateTempSubdirectory("coder-git-images-").FullName;
        var first = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        var second = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
        Directory.CreateDirectory(Path.Combine(folder, "one"));
        Directory.CreateDirectory(Path.Combine(folder, "two"));
        await File.WriteAllBytesAsync(Path.Combine(folder, "one", "icon.png"), first, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(folder, "two", "icon.png"), second, TestContext.Current.CancellationToken);
        Git(folder, "init", "-q");
        Git(folder, "add", ".");
        var (window, workbench) = CreateWindow();
        try
        {
            workbench.OpenFolder(folder);
            window.Show();
            var scm = workbench.SourceControl;
            await WaitUntil(() => scm.Rows.OfType<SourceControlFileRow>().Count() == 2, () => scm.Message);

            var rows = scm.Rows.OfType<SourceControlFileRow>().OrderBy(row => row.Change.Path, StringComparer.Ordinal).ToList();
            await scm.OpenChangesAsync(rows[0]);
            var firstCopy = Assert.IsType<ImageTabViewModel>(workbench.Editors.ActiveTab).FilePath!;
            await scm.OpenChangesAsync(rows[1]);
            var secondCopy = Assert.IsType<ImageTabViewModel>(workbench.Editors.ActiveTab).FilePath!;

            Assert.NotEqual(firstCopy, secondCopy);
            Assert.Equal(first, await File.ReadAllBytesAsync(firstCopy, TestContext.Current.CancellationToken));
            Assert.Equal(second, await File.ReadAllBytesAsync(secondCopy, TestContext.Current.CancellationToken));
            Assert.Equal(2, workbench.Editors.Tabs.OfType<ImageTabViewModel>().Count());

            // Opened again: the tab it already has comes back, asking the viewer to read the file again.
            var tab = Assert.IsType<ImageTabViewModel>(workbench.Editors.ActiveTab);
            var version = tab.Version;
            await scm.OpenChangesAsync(rows[1]);
            Assert.Same(tab, workbench.Editors.ActiveTab);
            Assert.Equal(version + 1, tab.Version);
        }
        finally
        {
            window.Close();
            DeleteFolder(folder);
        }
    }

    /// <summary>
    /// Coder as git's editor, end to end: a real "git rebase -i" runs the built Coder.exe with --wait, which
    /// hands the plan to this workbench over the pipe. The Interactive Rebase view reorders and drops
    /// commits and Start lets git go on; closing the tab instead aborts and leaves the branch as it was.
    /// </summary>
    [AvaloniaFact]
    public async Task Git_rebase_waits_for_the_interactive_rebase_view()
    {
        var coder = Path.Combine(AppContext.BaseDirectory, "Coder.exe");
        if (!GitRepository.IsGitInstalled || !OperatingSystem.IsWindows() || !File.Exists(coder))
        {
            Assert.Skip("Needs git, Windows and the built Coder.exe.");
            return;
        }

        var folder = Directory.CreateTempSubdirectory("coder-git-rebase-").FullName;
        var profile = Directory.CreateTempSubdirectory("coder-wait-profile-").FullName;
        Git(folder, "init", "-q", "-b", "main");
        Git(folder, "config", "user.email", "test@example.com");
        Git(folder, "config", "user.name", "Test");
        foreach (var name in new[] { "base", "b", "c" })
        {
            await File.WriteAllTextAsync(Path.Combine(folder, name + ".txt"), name, TestContext.Current.CancellationToken);
            Git(folder, "add", ".");
            Git(folder, "commit", "-q", "-m", $"add {name}");
        }

        var (window, workbench) = CreateWindow();
        using var server = new OpenRequestServer(
            Path.Combine(profile, "settings.json"),
            () => (DateTime.UtcNow.Ticks, folder),
            (paths, cancellationToken) => Dispatcher.UIThread.InvokeAsync(() => Task.WhenAll(paths.Select(path => workbench.OpenAndWaitAsync(path, cancellationToken)))),
            _ => Task.CompletedTask);
        server.Start();
        try
        {
            workbench.OpenFolder(folder);
            window.Show();

            // Reorder and drop, then Start: git finishes the rebase.
            var rebase = StartRebase(folder, coder, profile, "HEAD~2");
            await WaitUntil(() => workbench.Editors.ActiveTab is RebaseTabViewModel, () => "the plan never arrived", seconds: 30);
            var view = Assert.IsType<RebaseTabViewModel>(workbench.Editors.ActiveTab);
            Assert.Equal(["add b", "add c"], view.Rows.Select(row => row.Text));
            Assert.Contains("onto", view.Summary, StringComparison.Ordinal);
            Dispatcher.UIThread.RunJobs();
            Save(window, "git-rebase-view");

            view.Move(view.Rows[1], -1);
            view.Rows[1].Action = RebaseAction.Drop;
            Dispatcher.UIThread.RunJobs();
            Save(window, "git-rebase-view-edited");
            await view.StartAsync();
            await WaitUntil(() => rebase.HasExited, () => "git is still waiting", seconds: 30);
            Assert.True(rebase.ExitCode == 0, await RebaseErrors[rebase]);
            Assert.Equal("add c\nadd base", Git(folder, "log", "--format=%s").Trim().Replace("\r", string.Empty, StringComparison.Ordinal));
            Assert.False(File.Exists(Path.Combine(folder, "b.txt")));
            Assert.DoesNotContain(workbench.Editors.Tabs, tab => tab is RebaseTabViewModel);

            // Closing the tab aborts: git stops, the branch is untouched.
            var head = Git(folder, "rev-parse", "HEAD").Trim();
            rebase = StartRebase(folder, coder, profile, "HEAD~1");
            await WaitUntil(() => workbench.Editors.ActiveTab is RebaseTabViewModel, () => "the plan never arrived", seconds: 30);
            await workbench.Editors.CloseAsync(workbench.Editors.ActiveTab!);
            await WaitUntil(() => rebase.HasExited, () => "git is still waiting", seconds: 30);
            Assert.Equal(head, Git(folder, "rev-parse", "HEAD").Trim());
            Assert.False(Directory.Exists(Path.Combine(folder, ".git", "rebase-merge")));
        }
        finally
        {
            window.Close();
            DeleteFolder(folder);
            DeleteFolder(profile);
        }
    }

    private static readonly Dictionary<Process, Task<string>> RebaseErrors = [];

    private static Process StartRebase(string folder, string coder, string profile, string onto)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in (string[])["rebase", "-i", onto])
        {
            start.ArgumentList.Add(argument);
        }

        // git runs its editors through sh, with the file appended: "Coder.exe --user-data-dir … --wait <file>".
        start.Environment["GIT_SEQUENCE_EDITOR"] = $"'{coder.Replace('\\', '/')}' --user-data-dir '{profile.Replace('\\', '/')}' --wait";
        start.Environment["GIT_EDITOR"] = "true";
        var process = Process.Start(start)!;
        _ = process.StandardOutput.ReadToEndAsync();
        RebaseErrors[process] = process.StandardError.ReadToEndAsync();
        return process;
    }

    private static void DeleteFolder(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // git's read-only object files, or a process still closing: the temp folder is cleaned later
        }
    }
}
