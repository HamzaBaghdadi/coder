using Avalonia.Input.Platform;
using Coder.App.Services;
using Coder.App.Theme;
using Coder.App.Workbench;
using Coder.Core.Ai;
using Coder.Core.Extensions;
using Coder.Core.Files;
using Coder.Core.Lsp;
using Coder.Core.Sync;
using Coder.Core.Themes;
using Coder.Presentation.Agent;
using Coder.Presentation.Settings;
using Coder.Presentation.Workbench;

namespace Coder.App;

/// <summary>
/// The one place where concrete implementations are chosen and wired together. The object graph is
/// small, so plain constructor injection keeps it explicit without a container.
/// </summary>
public static class CompositionRoot
{
    /// <summary>One client for the marketplace: requests name only the app, never the user.</summary>
    private static readonly HttpClient Http = CreateHttp();

    /// <summary>
    /// The GitHub OAuth app Settings Sync signs in with (device flow: a public client id, no secret).
    /// <c>CODER_GITHUB_CLIENT_ID</c> overrides it, e.g. to test with another app.
    /// </summary>
    private static string GitHubClientId =>
        Environment.GetEnvironmentVariable("CODER_GITHUB_CLIENT_ID") is { Length: > 0 } id ? id : DefaultGitHubClientId;

    private const string DefaultGitHubClientId = "Ov23liRohqWd9TkfvPUr";

    public static MainWindow CreateMainWindow(IReadOnlyList<string> args, ISettingsStore settings)
    {
        MainWindow? window = null;
        var dialogs = new DialogService(() => window!);
        var dataFolder = settings is JsonSettingsStore store
            ? Path.GetDirectoryName(store.FilePath)!
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Coder");

        // Themes from extensions installed in Coder, and loose theme files in "themes".
        var extensions = new ExtensionStore(Path.Combine(dataFolder, "extensions"), Http);
        var retired = extensions.RemoveRetired(); // features Coder now has itself (Error Lens): their extensions go
        var themesFolder = Path.Combine(dataFolder, "themes");
        var themes = new ThemeCatalog([extensions.Folder], themesFolder, extensions.IsDisabledFolder);
        var userSettings = settings.Load();
        List<IExtensionSource> sources = []; // in this order in the results: Coder's own registry first
        if (userSettings.ExtensionRegistry is { Length: > 0 } registry)
        {
            sources.Add(new CoderRegistrySource(Http, registry));
        }

        if (userSettings.OpenVsx)
        {
            sources.Add(new OpenVsxSource(Http));
        }

        // Language servers and tools Coder ships: bundled next to the app, or installed on first use into "servers" next to settings.json.
        var managed = new ManagedServers([Path.Combine(AppContext.BaseDirectory, "servers")], Path.Combine(dataFolder, "servers"));
        var workbench = new WorkbenchViewModel(new LocalFileSystem(), dialogs, settings, new ProcessLanguageServerLauncher(managed), themes, managed, extensions, sources, new VelopackUpdateService());
        // Coder Agent: the user's own providers. Keys are encrypted with DPAPI next to settings.json, never inside it.
        // Chat history: one JSON file per chat in "agent/chats" next to settings.json.
        workbench.EnableAgent(new AgentServices(AgentHttp, new DpapiApiKeyStore(Path.Combine(dataFolder, "agent", "api-keys.bin")), new ShellCommandRunner())
        {
            History = new Coder.Core.Ai.ChatHistoryStore(Path.Combine(dataFolder, "agent", "chats")),
            // "Fork code from a message": snapshots of the open folder before each message, in "agent/checkpoints".
            Checkpoints = new Coder.Core.Git.WorkspaceCheckpoints(Path.Combine(dataFolder, "agent", "checkpoints")),
        });
        ThemeManager.Follow(workbench, themes); // before the window is built, so it opens in the right colors
        window = new MainWindow(workbench);
        CrashReporter.Install(message => workbench.StatusBar.Message = message);
        workbench.Updates.StartBackgroundChecks(); // quietly, after start-up; offers a restart when a new version is ready
        workbench.SourceControl.Blame.Avatars = new Coder.Core.Git.CommitAvatars(Http); // authors' pictures in the blame card (GitHub)

        // Settings Sync: the GitHub token is encrypted with DPAPI next to settings.json, never inside it.
        var syncFolder = Path.Combine(dataFolder, "sync");
        if (OperatingSystem.IsWindows())
        {
            EnableWindowsIntegration(window, workbench);
        }

        var sync = workbench.EnableSettingsSync(
            new SettingsSyncService(Http, GitHubClientId, syncFolder, new DpapiTokenStore(Path.Combine(syncFolder, "github-token.bin"))),
            uri => _ = window.Launcher.LaunchUriAsync(uri),
            async text =>
            {
                if (window.Clipboard is { } clipboard)
                {
                    await clipboard.SetTextAsync(text);
                }
            });
        window.Opened += (_, _) => _ = sync.StartAsync(); // pull quietly once the window is up
        if (retired.Count > 0)
        {
            window.Opened += (_, _) => workbench.StatusBar.Message = string.Join(" ", retired) + " Its extension was removed.";
        }

        // Extension programs (Claude Code...): their commands now, the programs once the window can ask consent.
        var extensionHost = workbench.EnableExtensionHost();
        window.Opened += (_, _) => _ = extensionHost.StartAsync();
        window.Opened += (_, _) => _ = workbench.Extensions.CheckForUpdatesAsync(); // quietly: newer versions get an Update button and a badge

        ListenForOpenRequests(window, workbench, settings is JsonSettingsStore jsonStore ? jsonStore.FilePath : JsonSettingsStore.DefaultPath);

        if (args.Count > 0)
        {
            OpenFromCommandLine(workbench, args);
        }
        else
        {
            workbench.RestoreLastFolder();
        }

        return window;
    }

    /// <summary>
    /// Coder Agent's client: no overall timeout, since replies stream for minutes (each request is
    /// cancelled by Stop, and listing models has its own limit).
    /// </summary>
    private static readonly HttpClient AgentHttp = CreateAgentHttp();

    private static HttpClient CreateAgentHttp()
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SemiCoder/1.0");
        return http;
    }

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SemiCoder/1.0");
        return http;
    }

    /// <summary>
    /// "Set Up Semi Coder in Windows": the terminal command (and its name), File Explorer's menu, git's editor.
    /// Asked on the first start after installing.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void EnableWindowsIntegration(MainWindow window, WorkbenchViewModel workbench)
    {
        // The taskbar's right-click list: recent folders and "New Window".
        window.Opened += (_, _) => JumpList.Update(workbench.RecentFolders);
        workbench.RecentFolders.CollectionChanged += (_, _) => JumpList.Update(workbench.RecentFolders);

        var shell = ShellIntegration.ForThisApp();
        workbench.EnableShellIntegration(shell, () => ShellSetupDialog.ShowAsync(window, shell, firstRun: false));
        if (Program.FirstRun)
        {
            window.Opened += async (_, _) =>
            {
                if (await ShellSetupDialog.ShowAsync(window, shell, firstRun: true) is { } message)
                {
                    workbench.StatusBar.Message = message;
                }
            };
        }
    }

    /// <summary>
    /// <c>coder --wait file</c> from a terminal (git's editor): this window opens the file, comes to the
    /// front, and answers once the tab is closed. See <see cref="OpenRequests"/>.
    /// </summary>
    private static void ListenForOpenRequests(MainWindow window, WorkbenchViewModel workbench, string settingsPath)
    {
        var lastActive = DateTime.UtcNow.Ticks;
        var folder = workbench.Explorer.RootPath ?? string.Empty;
        window.Activated += (_, _) => Interlocked.Exchange(ref lastActive, DateTime.UtcNow.Ticks);
        workbench.Explorer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(workbench.Explorer.RootPath))
            {
                Volatile.Write(ref folder, workbench.Explorer.RootPath ?? string.Empty);
            }
        };

        var server = new OpenRequestServer(
            settingsPath,
            () => (Interlocked.Read(ref lastActive), Volatile.Read(ref folder)),
            (paths, cancellationToken) => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
            {
                if (window.WindowState == Avalonia.Controls.WindowState.Minimized)
                {
                    window.WindowState = Avalonia.Controls.WindowState.Normal;
                }

                window.Activate();
                await Task.WhenAll(paths.Select(path => workbench.OpenAndWaitAsync(path, cancellationToken)));
            }),
            paths => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => OpenFromRequestAsync(window, workbench, paths)));
        server.Start();
        window.Closed += (_, _) => server.Dispose();
    }

    /// <summary>
    /// <c>coder path</c> handed over from a terminal: the window comes to the front and opens the files. A folder
    /// arrives only when it is this window's already (nothing to do) or with <c>-r</c> (it replaces the folder).
    /// </summary>
    internal static async Task OpenFromRequestAsync(MainWindow window, WorkbenchViewModel workbench, IReadOnlyList<string> paths)
    {
        if (window.WindowState == Avalonia.Controls.WindowState.Minimized)
        {
            window.WindowState = Avalonia.Controls.WindowState.Normal;
        }

        window.Activate();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                if (!string.Equals(Path.TrimEndingDirectorySeparator(workbench.Explorer.RootPath ?? string.Empty), Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase))
                {
                    workbench.OpenFolder(path);
                }
            }
            else if (File.Exists(path))
            {
                await workbench.OpenFileAsync(path);
            }
        }
    }

    /// <summary><c>coder &lt;folder&gt;</c> opens a folder, <c>coder &lt;file&gt;</c> opens a file.</summary>
    private static void OpenFromCommandLine(WorkbenchViewModel workbench, IReadOnlyList<string> args)
    {
        foreach (var arg in args)
        {
            if (arg == JumpList.NewWindowArgument)
            {
                continue; // an empty window: having an argument at all already skips restoring the last folder
            }

            var path = Path.GetFullPath(arg);
            if (Directory.Exists(path))
            {
                workbench.OpenFolder(path);
            }
            else if (File.Exists(path))
            {
                _ = workbench.OpenFileAsync(path);
            }
        }
    }
}
