using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Coder.App.Services;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// <c>coder file</c> opens the file in the running window; <c>coder folder</c> brings forward the window that
    /// has it, and leaves any other folder to a new window unless <c>-r</c> asks to reuse this one.
    /// </summary>
    [AvaloniaFact]
    public async Task Coder_command_opens_files_in_the_running_window()
    {
        var folder = Directory.CreateTempSubdirectory("coder-open-").FullName;
        var other = Directory.CreateTempSubdirectory("coder-open-other-").FullName;
        var profile = Directory.CreateTempSubdirectory("coder-open-profile-").FullName;
        var settings = Path.Combine(profile, "settings.json");
        var file = Path.Combine(folder, "notes.md");
        await File.WriteAllTextAsync(file, "# notes", TestContext.Current.CancellationToken);
        var (window, workbench) = CreateWindow();
        using var server = new OpenRequestServer(
            settings,
            () => (DateTime.UtcNow.Ticks, workbench.Explorer.RootPath ?? string.Empty),
            (_, _) => Task.CompletedTask,
            paths => Dispatcher.UIThread.InvokeAsync(() => CompositionRoot.OpenFromRequestAsync(window, workbench, paths)));
        server.Start();
        try
        {
            workbench.OpenFolder(folder);
            window.Show();

            // The client blocks until the window answers, so it runs off the UI thread while the UI keeps going.
            async Task<bool> HandOff(string path, bool reuse)
            {
                var handOff = Task.Run(() => OpenRequests.TryHandOff(settings, [path], reuse));
                await WaitUntil(() => handOff.IsCompleted, () => "the window never answered", seconds: 20);
                return await handOff;
            }

            Assert.True(await HandOff(file, reuse: false));
            Assert.Equal(file, workbench.Editors.ActiveTab?.FilePath);

            Assert.True(await HandOff(folder, reuse: false)); // its own folder: just brought forward
            Assert.Equal(folder, workbench.Explorer.RootPath);
            Assert.Equal(file, workbench.Editors.ActiveTab?.FilePath);

            Assert.False(await HandOff(other, reuse: false)); // another folder: a window of its own
            Assert.Equal(folder, workbench.Explorer.RootPath);

            Assert.True(await HandOff(other, reuse: true)); // coder -r other
            Assert.Equal(other, workbench.Explorer.RootPath);
        }
        finally
        {
            window.Close();
            DeleteFolder(folder);
            DeleteFolder(other);
            DeleteFolder(profile);
        }
    }
}
