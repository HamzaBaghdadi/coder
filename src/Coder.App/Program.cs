using Avalonia;
using Coder.App.Services;
using Coder.Presentation.Settings;

namespace Coder.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // File Explorer starts Coder this way for Windows 11's "Open with Semi Coder": no window, just the command.
        if (OperatingSystem.IsWindows() && ExplorerMenuServer.IsServerLaunch(args))
        {
            return ExplorerMenuServer.Run();
        }

        // The installer, updater and uninstaller start Coder just to run these, then it exits. A fresh
        // install sets nothing up: the first start asks ("Set Up Semi Coder"). Updates keep what was chosen
        // (installs from before there was a choice had the command and the menu); uninstalling removes it.
        var app = Velopack.VelopackApp.Build();
        if (OperatingSystem.IsWindows())
        {
            app = app.OnAfterInstallFastCallback(_ => SetUpShell(ShellHook.Install))
                .OnAfterUpdateFastCallback(_ => SetUpShell(ShellHook.Update))
                .OnBeforeUninstallFastCallback(_ => SetUpShell(ShellHook.Uninstall))
                .OnFirstRun(_ => FirstRun = true);
        }

        app.Run();

        var (userDataDir, paths) = ParseArguments(args);
        var settingsPath = JsonSettingsStore.DefaultPath;
        if (userDataDir is not null)
        {
            settingsPath = Path.Combine(userDataDir, "settings.json");
            CrashReporter.LogDirectory = Path.Combine(userDataDir, "logs");
        }

        if (OpenRequests.IsWait(args))
        {
            // git's editor: hand the files to a Coder window and return once they're closed.
            return OpenRequests.RunClient(settingsPath, paths, userDataDir is null ? [] : ["--user-data-dir", userDataDir]);
        }

        // coder file.ts / coder folder: into the window that is already open, when there is one to use.
        var newWindow = args.Any(arg => arg is "--new-window" or "-n");
        var reuseWindow = args.Any(arg => arg is "--reuse-window" or "-r");
        if (!newWindow && paths.Length > 0 && OpenRequests.TryHandOff(settingsPath, paths, reuseWindow))
        {
            return 0;
        }

        if (OperatingSystem.IsWindows())
        {
            JumpList.UseInstalledAppId(); // one taskbar icon with the pinned one, and its jump list
        }

        return BuildAvaloniaApp(new JsonSettingsStore(settingsPath)).StartWithClassicDesktopLifetime(paths);
    }

    /// <summary>True on the first start after installing: "Set Up Semi Coder" asks how Coder should fit into Windows.</summary>
    public static bool FirstRun { get; private set; }

    private enum ShellHook
    {
        Install,
        Update,
        Uninstall,
    }

    /// <summary>An installer hook: must be quick and must never fail the install.</summary>
    private static void SetUpShell(ShellHook hook)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var shell = ShellIntegration.ForThisApp();
            switch (hook)
            {
                case ShellHook.Install when shell.HasSavedOptions: // installed again: as it was chosen before
                case ShellHook.Update:
                    shell.Apply(shell.Options);
                    break;
                case ShellHook.Uninstall:
                    shell.Uninstall();
                    break;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            // Coder works without it; "Set Up Semi Coder" in the command palette can try again.
        }
    }

    /// <summary>
    /// <c>coder [--user-data-dir &lt;folder&gt;] [--wait] [paths...]</c>. The data folder keeps settings and logs
    /// apart from the default profile (a portable install, or a second instance for testing). <c>--wait</c>
    /// (<c>-w</c>) returns only once the files' tabs are closed, as git's editor needs.
    /// </summary>
    private static (string? UserDataDir, string[] Paths) ParseArguments(string[] args)
    {
        string? userDataDir = null;
        var paths = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--user-data-dir" && i + 1 < args.Length)
            {
                userDataDir = Path.GetFullPath(args[++i]);
            }
            else if (args[i] is "--wait" or "-w" or "--reuse-window" or "-r")
            {
                // handled in Main
            }
            else if (args[i] == "-n")
            {
                paths.Add("--new-window"); // the window opens empty, like --new-window
            }
            else
            {
                paths.Add(args[i]);
            }
        }

        return (userDataDir, paths.ToArray());
    }

    /// <summary>
    /// The renderer is chosen before the platform starts, so the "GPU acceleration" preference is read
    /// here. GPU rendering scrolls smoother; software rendering roughly halves memory use.
    /// </summary>
    public static AppBuilder BuildAvaloniaApp(ISettingsStore settings)
    {
        var builder = AppBuilder.Configure(() => new App(settings))
            .UsePlatformDetect()
            .LogToTrace();

        if (settings.Load().GpuAcceleration)
        {
            return builder;
        }

        return builder
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] })
            .With(new AvaloniaNativePlatformOptions { RenderingMode = [AvaloniaNativeRenderingMode.Software] });
    }
}
