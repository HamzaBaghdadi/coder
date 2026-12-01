using System.Text.RegularExpressions;

namespace Coder.Presentation.Services;

/// <summary>
/// How Coder fits into Windows, chosen in "Set Up Semi Coder" (on first start, and from the command palette).
/// </summary>
/// <param name="AddCommand">A terminal command on the user's PATH (<c>coder .</c>, <c>coder file.ts</c>).</param>
/// <param name="CommandName">Its name: <c>coder</c> unless the user picks another.</param>
/// <param name="ExplorerMenu">"Open with Semi Coder" when right-clicking files, folders and folder backgrounds.</param>
/// <param name="ModernMenu">Also in Windows 11's first right-click menu, not only under "Show more options".</param>
/// <param name="GitEditor">git's editor is Coder (<c>core.editor "coder --wait"</c>).</param>
public sealed partial record ShellOptions(
    bool AddCommand = true,
    string CommandName = ShellOptions.DefaultCommandName,
    bool ExplorerMenu = true,
    bool ModernMenu = false,
    bool GitEditor = false)
{
    public const string DefaultCommandName = "coder";

    /// <summary>A file name that works in cmd, PowerShell and Git Bash: letters, digits, '.', '_' and '-'.</summary>
    public static bool IsValidCommandName(string name) => CommandNamePattern().IsMatch(name);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,31}$")]
    private static partial Regex CommandNamePattern();
}

/// <summary>The terminal command, File Explorer's "Open with Semi Coder" and git's editor; implemented by the app (Windows).</summary>
public interface IShellIntegration
{
    bool IsInstalled { get; }

    /// <summary>What is set up now (the last choices applied), or the defaults when nothing was chosen yet.</summary>
    ShellOptions Options { get; }

    /// <summary>Is Windows 11's first right-click menu available here (Windows 11 with Developer Mode, or a signed package)?</summary>
    bool SupportsModernMenu { get; }

    /// <summary>Sets up exactly what <paramref name="options"/> asks for and removes the rest; returns what to tell the user.</summary>
    /// <exception cref="IOException">The scripts couldn't be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The registry or the folder refused.</exception>
    string Apply(ShellOptions options);

    /// <summary>Puts the command on PATH and adds "Open with Semi Coder" (keeping the chosen name); returns what to tell the user.</summary>
    string Install();

    /// <summary>Takes everything away again; returns what to tell the user.</summary>
    string Uninstall();
}
