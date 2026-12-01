using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using Coder.Presentation.Services;
using Microsoft.Win32;

namespace Coder.App.Services;

/// <summary>
/// Coder in Windows, like VS Code: a terminal command (<c>coder</c>, <c>coder .</c>, <c>coder file.ts</c>,
/// <c>coder --wait</c>) under a name the user picks, "Open with Semi Coder" when right-clicking a file, a folder
/// or a folder's background (optionally in Windows 11's first menu too), and Coder as git's editor. Each
/// is optional (<see cref="ShellOptions"/>, saved next to the scripts). Everything is per user
/// (HKEY_CURRENT_USER and the user's PATH), so it needs no administrator rights.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ShellIntegration : IShellIntegration
{
    public const string MenuText = "Open with Semi Coder";
    private const string Verb = "Coder";
    private const string OptionsFile = "windows-integration.json";
    private static readonly string[] MenuKeys = [@"Software\Classes\*\shell", @"Software\Classes\Directory\shell", @"Software\Classes\Directory\Background\shell", @"Software\Classes\Drive\shell"];

    private readonly RegistryKey _root;
    private readonly string _exe;
    private readonly string _bin;
    private readonly bool _broadcast;
    private readonly Windows11Menu? _modernMenu;
    private readonly Func<IReadOnlyList<string>, (int ExitCode, string Output)> _git;

    /// <param name="root">Where the keys go: HKEY_CURRENT_USER, or a throwaway key in tests.</param>
    /// <param name="exe">Coder.exe; Velopack keeps it at the same path across updates (…\Coder\current\Coder.exe).</param>
    /// <param name="bin">The folder put on PATH, holding the command's scripts; the chosen options are saved next to it.</param>
    /// <param name="modernMenu">Windows 11's first right-click menu, where it can be offered.</param>
    /// <param name="git">Runs <c>git</c> with arguments (for <c>core.editor</c>); tests pass a fake.</param>
    public ShellIntegration(RegistryKey root, string exe, string bin, bool broadcast = true, Windows11Menu? modernMenu = null,
        Func<IReadOnlyList<string>, (int ExitCode, string Output)>? git = null)
    {
        _root = root;
        _exe = exe;
        _bin = bin;
        _broadcast = broadcast;
        _modernMenu = modernMenu;
        _git = git ?? RunGit;
    }

    /// <summary>For the running Coder: an installed one keeps its scripts next to its "current" folder.</summary>
    public static ShellIntegration ForThisApp()
    {
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Coder.exe");
        var folder = Path.GetDirectoryName(exe)!;
        var bin = string.Equals(Path.GetFileName(folder), "current", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(Path.GetDirectoryName(folder)!, "bin")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Coder", "bin");
        return new ShellIntegration(Registry.CurrentUser, exe, bin, modernMenu: new Windows11Menu(exe, Path.GetDirectoryName(bin)!));
    }

    public string BinFolder => _bin;

    private string OptionsPath => Path.Combine(Path.GetDirectoryName(_bin)!, OptionsFile);

    /// <summary>True once the user has chosen (or an earlier version set everything up): then updates re-apply the choice.</summary>
    public bool HasSavedOptions => File.Exists(OptionsPath);

    public ShellOptions Options => LoadOptions() ?? new ShellOptions();

    public bool SupportsModernMenu => _modernMenu?.IsSupported == true;

    public bool IsInstalled
    {
        get
        {
            var name = Options.CommandName;
            return File.Exists(Path.Combine(_bin, name + ".cmd")) && PathEntries().Contains(_bin, StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>"Install": the command and the classic menu on, the other choices as they were.</summary>
    public string Install() => Apply(Options with { AddCommand = true, ExplorerMenu = true });

    public string Apply(ShellOptions options)
    {
        if (!ShellOptions.IsValidCommandName(options.CommandName))
        {
            throw new ArgumentException($"\"{options.CommandName}\" can't be a command name: use letters, digits, '.', '_' or '-'.", nameof(options));
        }

        var previous = LoadOptions();
        var done = new List<string>();

        // The terminal command: scripts named after it, the folder on PATH. A renamed command loses its old scripts.
        if (previous is not null && !string.Equals(previous.CommandName, options.CommandName, StringComparison.OrdinalIgnoreCase))
        {
            DeleteScripts(previous.CommandName);
        }

        if (options.AddCommand)
        {
            WriteScripts(options.CommandName);
            var entries = PathEntries();
            if (!entries.Contains(_bin, StringComparer.OrdinalIgnoreCase))
            {
                SetPath([.. entries, _bin]);
            }

            done.Add($"type \"{options.CommandName} .\" in a new terminal");
        }
        else
        {
            DeleteScripts(options.CommandName);
            RemoveFromPath();
        }

        // Right-click a file, a folder, or the empty space in a folder.
        if (options.ExplorerMenu)
        {
            AddVerb(MenuKeys[0], "\"%1\"");
            AddVerb(MenuKeys[1], "\"%V\"");
            AddVerb(MenuKeys[2], "\"%V\"");
            AddVerb(MenuKeys[3], "\"%V\"");
            done.Add($"right-click in File Explorer and choose \"{MenuText}\"");
        }
        else
        {
            RemoveVerbs();
        }

        string? warning = null;
        if (_modernMenu is { } modern)
        {
            try
            {
                if (options.ExplorerMenu && options.ModernMenu && modern.IsSupported)
                {
                    if (!modern.IsRegisteredHere)
                    {
                        modern.Register(); // once: it points at "current", which updates keep (another copy is replaced)
                    }
                }
                else if (modern.IsRegistered)
                {
                    modern.Unregister();
                }
            }
            catch (Windows11MenuException exception)
            {
                warning = exception.Message; // the classic menu still works
                options = options with { ModernMenu = false };
            }
        }

        if (SetGitEditor(options.GitEditor, previous?.GitEditor == true) is { } gitProblem)
        {
            warning = warning is null ? gitProblem : $"{warning} {gitProblem}";
            options = options with { GitEditor = false };
        }
        else if (options.GitEditor)
        {
            done.Add("git opens commit messages and rebases in Semi Coder");
        }

        SaveOptions(options);
        Broadcast();
        var message = done.Count == 0 ? "Semi Coder isn't set up in Windows: no command, no menu." : $"Set up: {string.Join("; ", done)}.";
        return warning is null ? message : $"{message} {warning}";
    }

    public string Uninstall()
    {
        var options = Options;
        DeleteScripts(options.CommandName);
        DeleteScripts(ShellOptions.DefaultCommandName);
        RemoveFromPath();
        RemoveVerbs();
        try
        {
            if (_modernMenu?.IsRegistered == true)
            {
                _modernMenu.Unregister();
            }
        }
        catch (Windows11MenuException)
        {
            // Windows removes a package whose files are gone on its own
        }

        _ = SetGitEditor(false, options.GitEditor);
        try
        {
            File.Delete(OptionsPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // harmless
        }

        Broadcast();
        return $"Removed the \"{options.CommandName}\" command and \"{MenuText}\".";
    }

    /// <summary>
    /// <c>name.cmd</c> for cmd and PowerShell; <c>name</c> (no extension) for Git Bash, and for git itself,
    /// which runs its editor through sh. Both return at once, except with <c>--wait</c>.
    /// </summary>
    private void WriteScripts(string name)
    {
        Directory.CreateDirectory(_bin);
        File.WriteAllText(Path.Combine(_bin, name + ".cmd"),
            "@echo off\r\n"
            + "for %%A in (%*) do (\r\n"
            + "  if /i \"%%~A\"==\"--wait\" goto wait\r\n"
            + "  if /i \"%%~A\"==\"-w\" goto wait\r\n"
            + ")\r\n"
            + $"start \"\" \"{_exe}\" %*\r\n"
            + "exit /b 0\r\n"
            + ":wait\r\n"
            + $"\"{_exe}\" %*\r\n"
            + "exit /b %ERRORLEVEL%\r\n");
        var exe = _exe.Replace('\\', '/');
        File.WriteAllText(Path.Combine(_bin, name),
            "#!/usr/bin/env sh\n"
            + "for arg in \"$@\"; do\n"
            + $"  case \"$arg\" in --wait|-w) exec \"{exe}\" \"$@\" ;; esac\n"
            + "done\n"
            + $"\"{exe}\" \"$@\" >/dev/null 2>&1 &\n");
    }

    private void DeleteScripts(string name)
    {
        foreach (var script in new[] { name + ".cmd", name })
        {
            try
            {
                File.Delete(Path.Combine(_bin, script));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // left behind harmlessly
            }
        }
    }

    private void RemoveFromPath()
    {
        var entries = PathEntries();
        if (entries.Contains(_bin, StringComparer.OrdinalIgnoreCase))
        {
            SetPath(entries.Where(e => !string.Equals(e, _bin, StringComparison.OrdinalIgnoreCase)).ToList());
        }
    }

    private void RemoveVerbs()
    {
        foreach (var key in MenuKeys)
        {
            _root.DeleteSubKeyTree($@"{key}\{Verb}", throwOnMissingSubKey: false);
        }
    }

    /// <summary>
    /// git's editor: Coder.exe itself with <c>--wait</c>, by its full path, so it works in terminals opened
    /// before the command was on PATH. Turning it off only clears the setting if it is still Coder's.
    /// Returns a problem to tell the user, or null.
    /// </summary>
    private string? SetGitEditor(bool on, bool wasOn)
    {
        var value = GitEditorValue;
        try
        {
            if (on)
            {
                return _git(["config", "--global", "core.editor", value]).ExitCode == 0 ? null : "git's editor couldn't be set.";
            }

            if (wasOn)
            {
                var (code, current) = _git(["config", "--global", "--get", "core.editor"]);
                if (code == 0 && current.Trim() == value)
                {
                    _git(["config", "--global", "--unset", "core.editor"]);
                }
            }

            return null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return on ? "git isn't installed, so it can't use Semi Coder as its editor." : null;
        }
    }

    /// <summary>What <c>core.editor</c> is set to: quoted for sh, with forward slashes.</summary>
    public string GitEditorValue => $"'{_exe.Replace('\\', '/')}' --wait";

    private static (int ExitCode, string Output) RunGit(IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(Coder.Core.Lsp.ExecutableLocator.Find("git") ?? "git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("git didn't start.");
        var output = process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit(10_000);
        return (process.ExitCode, output);
    }

    private ShellOptions? LoadOptions()
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(OptionsPath)) is not JsonObject json)
            {
                return null;
            }

            var defaults = new ShellOptions();
            var name = json["commandName"]?.GetValue<string>();
            return new ShellOptions(
                json["addCommand"]?.GetValue<bool>() ?? defaults.AddCommand,
                name is not null && ShellOptions.IsValidCommandName(name) ? name : defaults.CommandName,
                json["explorerMenu"]?.GetValue<bool>() ?? defaults.ExplorerMenu,
                json["modernMenu"]?.GetValue<bool>() ?? defaults.ModernMenu,
                json["gitEditor"]?.GetValue<bool>() ?? defaults.GitEditor);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private void SaveOptions(ShellOptions options)
    {
        var json = new JsonObject
        {
            ["addCommand"] = options.AddCommand,
            ["commandName"] = options.CommandName,
            ["explorerMenu"] = options.ExplorerMenu,
            ["modernMenu"] = options.ModernMenu,
            ["gitEditor"] = options.GitEditor,
        };
        Directory.CreateDirectory(Path.GetDirectoryName(OptionsPath)!);
        File.WriteAllText(OptionsPath, json.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    private void AddVerb(string shell, string argument)
    {
        using var verb = _root.CreateSubKey($@"{shell}\{Verb}");
        verb.SetValue(null, MenuText);
        verb.SetValue("Icon", $"\"{_exe}\",0");
        using var command = verb.CreateSubKey("command");
        command.SetValue(null, $"\"{_exe}\" {argument}");
    }

    /// <summary>The user's own PATH (not the machine's), unexpanded, as the user set it.</summary>
    private List<string> PathEntries()
    {
        using var environment = _root.OpenSubKey("Environment");
        var value = environment?.GetValue("Path", string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
        return value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    private void SetPath(IReadOnlyList<string> entries)
    {
        using var environment = _root.CreateSubKey("Environment");
        environment.SetValue("Path", string.Join(';', entries), RegistryValueKind.ExpandString);
    }

    /// <summary>Tells Explorer and new terminals that PATH changed, so no sign-out is needed.</summary>
    private void Broadcast()
    {
        if (_broadcast)
        {
            _ = SendMessageTimeout(new IntPtr(0xFFFF), 0x001A, IntPtr.Zero, "Environment", 0x0002, 2000, out _); // HWND_BROADCAST, WM_SETTINGCHANGE, SMTO_ABORTIFHUNG
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED: the right-click menu refreshes
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("shell32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
