using Avalonia.Headless.XUnit;
using Avalonia.Threading;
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
    /// A folder without git gets "Initialize Repository"; images in the changes and the history open in the image
    /// viewer (git's exact bytes for a staged, deleted or committed copy) instead of "a binary file"; and Commit
    /// (Amend) folds staged changes into the last commit, keeping its message unless a new one is written.
    /// </summary>
    [AvaloniaFact]
    public async Task Source_control_initializes_shows_images_and_amends()
    {
        if (!GitRepository.IsGitInstalled)
        {
            Assert.Skip("git is not installed.");
            return;
        }

        var folder = Directory.CreateTempSubdirectory("coder-git-init-").FullName;
        // A tiny but real PNG (1×1), bytes a text round trip would break.
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        var image = Path.Combine(folder, "logo.png");
        await File.WriteAllBytesAsync(image, png, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "app.txt"), "one\n", TestContext.Current.CancellationToken);
        var workbench = new WorkbenchViewModel(new LocalFileSystem(), new NoDialogs(), new MemorySettingsStore());
        var window = new MainWindow(workbench) { Width = 1280, Height = 800 };
        try
        {
            workbench.OpenFolder(folder);
            window.Show();
            var scm = workbench.SourceControl;
            workbench.ShowSideBarView(SideBarView.SourceControl);
            Dispatcher.UIThread.RunJobs();

            // No repository: Initialize Repository creates one.
            Assert.False(scm.HasRepository);
            Assert.True(scm.CanInitialize);
            Save(window, "git-initialize");
            Button(window, "Initialize Repository").Command!.Execute(null);
            await WaitUntil(() => scm.HasRepository && scm.Rows.OfType<SourceControlFileRow>().Count() == 2, () => scm.Message);
            Assert.True(Directory.Exists(Path.Combine(folder, ".git")));
            Assert.False(scm.CanInitialize);
            Dispatcher.UIThread.RunJobs();
            Save(window, "git-commit-row");
            Git(folder, "config", "user.email", "test@example.com");
            Git(folder, "config", "user.name", "Test");
            Git(folder, "config", "core.autocrlf", "false");

            // An untracked image opens the file itself in the image viewer.
            await scm.OpenChangesAsync(scm.Rows.OfType<SourceControlFileRow>().Single(r => r.Change.FileName == "logo.png"));
            Assert.Equal(image, Assert.IsType<ImageTabViewModel>(workbench.Editors.ActiveTab).FilePath);
            Assert.Empty(scm.Message);

            // Staged: the index's copy, byte for byte.
            await scm.StageAsync(scm.Rows.OfType<SourceControlFileRow>().Single(r => r.Change.FileName == "logo.png"));
            await scm.OpenChangesAsync(scm.Rows.OfType<SourceControlFileRow>().Single(r => r.Change.FileName == "logo.png"));
            var staged = Assert.IsType<ImageTabViewModel>(workbench.Editors.ActiveTab).FilePath!;
            Assert.NotEqual(image, staged);
            Assert.Equal(png, await File.ReadAllBytesAsync(staged, TestContext.Current.CancellationToken));

            // Commit, then Commit (Amend) with nothing new written: one commit, its message kept.
            await scm.StageAllAsync();
            scm.CommitMessage = "Start";
            await scm.CommitAsync();
            await File.WriteAllTextAsync(Path.Combine(folder, "app.txt"), "one\ntwo\n", TestContext.Current.CancellationToken);
            await scm.RefreshAsync();
            await scm.StageAllAsync();
            await scm.AmendAsync();
            await scm.RefreshAsync();
            Assert.Equal("1", Git(folder, "rev-list", "--count", "HEAD").Trim());
            Assert.Equal("Start", Git(folder, "log", "-1", "--format=%s").Trim());
            Assert.Equal("one\ntwo\n", Git(folder, "show", "HEAD:app.txt"));
            Assert.Empty(scm.Rows.OfType<SourceControlFileRow>());

            // Amend with a new message rewords it; nothing staged and no message says what to do.
            scm.CommitMessage = "Start the app";
            await scm.AmendAsync();
            Assert.Equal(("1", "Start the app"), (Git(folder, "rev-list", "--count", "HEAD").Trim(), Git(folder, "log", "-1", "--format=%s").Trim()));
            await scm.AmendAsync();
            Assert.Contains("Stage changes or write a new message", scm.Message, StringComparison.Ordinal);

            // A deleted image shows its last committed copy; the history shows a commit's copy.
            File.Delete(image);
            await scm.RefreshAsync();
            await scm.OpenChangesAsync(scm.Rows.OfType<SourceControlFileRow>().Single(r => r.Change.FileName == "logo.png"));
            var deleted = Assert.IsType<ImageTabViewModel>(workbench.Editors.ActiveTab).FilePath!;
            Assert.Equal(png, await File.ReadAllBytesAsync(deleted, TestContext.Current.CancellationToken));

            await scm.History.RefreshAsync();
            var commit = scm.History.Rows.OfType<HistoryCommitRow>().First().Commit;
            await scm.History.OpenFileAtAsync(commit, image);
            var fromHistory = Assert.IsType<ImageTabViewModel>(workbench.Editors.ActiveTab).FilePath!;
            Assert.Equal(png, await File.ReadAllBytesAsync(fromHistory, TestContext.Current.CancellationToken));
            Assert.Contains(commit.Hash[..12], fromHistory, StringComparison.Ordinal);
            window.Close();
        }
        finally
        {
            DeleteEventually(folder);
        }
    }
}
