using Coder.App.Services;
using Coder.Presentation.Services;
using Microsoft.Win32;

namespace Coder.App.Tests;

/// <summary>
/// The "coder" command and "Open with Semi Coder", installed into a throwaway registry key and folder (never
/// the real PATH or File Explorer menu).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")] // skipped elsewhere
public sealed class ShellIntegrationTests : IDisposable
{
    private readonly string _keyPath = $@"Software\CoderTests\{Guid.NewGuid():N}";
    private readonly string _folder = Directory.CreateTempSubdirectory("coder-shell-").FullName;

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
            using (var parent = Registry.CurrentUser.OpenSubKey(@"Software\CoderTests"))
            {
                if (parent is { SubKeyCount: 0 })
                {
                    parent.Dispose();
                    Registry.CurrentUser.DeleteSubKey(@"Software\CoderTests", throwOnMissingSubKey: false);
                }
            }
        }

        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Installs_the_command_and_menu_and_removes_them_again()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        using var root = Registry.CurrentUser.CreateSubKey(_keyPath);
        using (var environment = root.CreateSubKey("Environment"))
        {
            environment.SetValue("Path", @"%USERPROFILE%\tools;C:\Other", RegistryValueKind.ExpandString);
        }

        var exe = Path.Combine(_folder, "current", "Coder.exe");
        var bin = Path.Combine(_folder, "bin");
        var shell = new ShellIntegration(root, exe, bin, broadcast: false);
        Assert.False(shell.IsInstalled);

        shell.Install();
        shell.Install(); // again (every update does): nothing doubles
        Assert.True(shell.IsInstalled);
        Assert.Contains($"start \"\" \"{exe}\" %*", File.ReadAllText(Path.Combine(bin, "coder.cmd")), StringComparison.Ordinal);
        Assert.Contains(exe.Replace('\\', '/'), File.ReadAllText(Path.Combine(bin, "coder")), StringComparison.Ordinal);
        Assert.Equal($@"%USERPROFILE%\tools;C:\Other;{bin}", PathValue(root)); // kept unexpanded, added once
        Assert.Equal(RegistryValueKind.ExpandString, root.OpenSubKey("Environment")!.GetValueKind("Path"));

        foreach (var (key, argument) in new[] { (@"*\shell", "\"%1\""), (@"Directory\shell", "\"%V\""), (@"Directory\Background\shell", "\"%V\"") })
        {
            using var verb = root.OpenSubKey($@"Software\Classes\{key}\Coder");
            Assert.NotNull(verb);
            Assert.Equal("Open with Semi Coder", verb.GetValue(null));
            Assert.Equal($"\"{exe}\" {argument}", verb.OpenSubKey("command")!.GetValue(null));
        }

        shell.Uninstall();
        Assert.False(shell.IsInstalled);
        Assert.Equal(@"%USERPROFILE%\tools;C:\Other", PathValue(root));
        Assert.Null(root.OpenSubKey(@"Software\Classes\*\shell\Coder"));
        Assert.Null(root.OpenSubKey(@"Software\Classes\Directory\Background\shell\Coder"));
        Assert.False(File.Exists(Path.Combine(bin, "coder.cmd")));
    }

    /// <summary>
    /// "Set Up Semi Coder": a command under another name (a rename removes the old scripts), each piece off on
    /// its own, git's editor set and only cleared while it is still Coder's, and the choice remembered.
    /// </summary>
    [Fact]
    public void Applies_each_choice_on_its_own_and_remembers_it()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        using var root = Registry.CurrentUser.CreateSubKey(_keyPath);
        var exe = Path.Combine(_folder, "current", "Coder.exe");
        var bin = Path.Combine(_folder, "bin");
        var gitCalls = new List<string>();
        var gitEditor = string.Empty;
        (int, string) Git(IReadOnlyList<string> args)
        {
            gitCalls.Add(string.Join(' ', args));
            switch (args)
            {
                case ["config", "--global", "core.editor", var value]:
                    gitEditor = value;
                    return (0, string.Empty);
                case ["config", "--global", "--get", "core.editor"]:
                    return (gitEditor.Length > 0 ? 0 : 1, gitEditor + "\n");
                case ["config", "--global", "--unset", "core.editor"]:
                    gitEditor = string.Empty;
                    return (0, string.Empty);
                default:
                    return (1, string.Empty);
            }
        }

        var shell = new ShellIntegration(root, exe, bin, broadcast: false, git: Git);
        Assert.False(shell.HasSavedOptions);
        Assert.Equal(new ShellOptions(), shell.Options); // nothing chosen yet: the defaults

        shell.Apply(new ShellOptions(CommandName: "cdr", GitEditor: true));
        Assert.True(shell.HasSavedOptions);
        Assert.True(shell.IsInstalled);
        Assert.True(File.Exists(Path.Combine(bin, "cdr.cmd")));
        Assert.True(File.Exists(Path.Combine(bin, "cdr")));
        Assert.False(File.Exists(Path.Combine(bin, "coder.cmd")));
        Assert.Equal($"'{exe.Replace('\\', '/')}' --wait", gitEditor);
        Assert.NotNull(root.OpenSubKey(@"Software\Classes\Directory\shell\Coder"));

        // --wait runs Coder in the foreground (git waits for it); otherwise it starts and returns.
        var cmd = File.ReadAllText(Path.Combine(bin, "cdr.cmd"));
        Assert.Contains("if /i \"%%~A\"==\"--wait\" goto wait", cmd, StringComparison.Ordinal);
        Assert.Contains($":wait\r\n\"{exe}\" %*", cmd, StringComparison.Ordinal);
        var sh = File.ReadAllText(Path.Combine(bin, "cdr"));
        Assert.Contains($"--wait|-w) exec \"{exe.Replace('\\', '/')}\" \"$@\"", sh, StringComparison.Ordinal);

        // Renamed, menu off: the old name's scripts and the menu go; PATH keeps the folder once.
        var reloaded = new ShellIntegration(root, exe, bin, broadcast: false, git: Git);
        Assert.Equal("cdr", reloaded.Options.CommandName);
        reloaded.Apply(reloaded.Options with { CommandName = "coder-dev", ExplorerMenu = false });
        Assert.False(File.Exists(Path.Combine(bin, "cdr.cmd")));
        Assert.True(File.Exists(Path.Combine(bin, "coder-dev.cmd")));
        Assert.Null(root.OpenSubKey(@"Software\Classes\Directory\shell\Coder"));
        Assert.Equal(1, PathValue(root)!.Split(';').Count(entry => entry == bin));

        // The user set another editor since: turning git's editor off leaves theirs alone.
        gitEditor = "vim";
        reloaded.Apply(reloaded.Options with { GitEditor = false });
        Assert.Equal("vim", gitEditor);

        // Command off: scripts and PATH entry go.
        reloaded.Apply(reloaded.Options with { AddCommand = false, GitEditor = true });
        reloaded.Apply(reloaded.Options with { GitEditor = false });
        Assert.Equal(string.Empty, gitEditor); // still Coder's: cleared
        Assert.False(File.Exists(Path.Combine(bin, "coder-dev.cmd")));
        Assert.DoesNotContain(bin, PathValue(root) ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.False(ShellOptions.IsValidCommandName("my coder"));
        Assert.Throws<ArgumentException>(() => reloaded.Apply(new ShellOptions(CommandName: "a&b")));
    }

    private static string? PathValue(RegistryKey root) =>
        root.OpenSubKey("Environment")!.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
}
