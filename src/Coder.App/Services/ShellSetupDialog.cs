using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Coder.App.Theme;
using Coder.Presentation.Services;

namespace Coder.App.Services;

/// <summary>
/// "Set Up Semi Coder": how Coder fits into Windows. Shown on the first start after installing (Velopack's
/// installer has no options page) and from the command palette. Every choice is optional.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ShellSetupDialog
{
    /// <summary>Asks, applies what was chosen, and returns what to tell the user (null when cancelled).</summary>
    public static async Task<string?> ShowAsync(Visual owner, ShellIntegration shell, bool firstRun)
    {
        var current = shell.HasSavedOptions ? shell.Options : new ShellOptions();
        var gitInstalled = Coder.Core.Lsp.ExecutableLocator.Find("git") is not null;

        var command = new CheckBox { Content = "Add a terminal command to PATH", IsChecked = current.AddCommand };
        var name = new TextBox { Text = current.CommandName, Width = 160, MaxLength = 32, PlaceholderText = ShellOptions.DefaultCommandName };
        var nameHint = Hint(string.Empty);
        void UpdateNameHint()
        {
            var typed = string.IsNullOrWhiteSpace(name.Text) ? ShellOptions.DefaultCommandName : name.Text.Trim();
            var other = Coder.Core.Lsp.ExecutableLocator.Find(typed);
            nameHint.Text = other is not null && !other.StartsWith(shell.BinFolder, StringComparison.OrdinalIgnoreCase)
                ? $"Another \"{typed}\" is already on PATH ({other}); it would run instead of Semi Coder."
                : $"Then \"{typed} .\" opens the current folder, \"{typed} file.ts\" a file, and \"{typed} --wait file\" waits until you close it.";
            nameHint.Foreground = other is not null && !other.StartsWith(shell.BinFolder, StringComparison.OrdinalIgnoreCase) ? Palette.Warning : Palette.TextMuted;
        }

        name.TextChanged += (_, _) =>
        {
            // Only what works as a file name in cmd, PowerShell and Git Bash.
            var text = name.Text ?? string.Empty;
            var clean = new string(text.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-').ToArray());
            if (clean != text)
            {
                name.Text = clean;
                name.CaretIndex = clean.Length;
                return;
            }

            UpdateNameHint();
        };
        UpdateNameHint();
        void UpdateName() => name.IsEnabled = command.IsChecked == true;
        command.IsCheckedChanged += (_, _) => UpdateName();
        UpdateName();

        var menu = new CheckBox { Content = "Add \"Open with Semi Coder\" to File Explorer's right-click menu", IsChecked = current.ExplorerMenu };
        var modern = new CheckBox
        {
            Content = "Show it in the first menu of Windows 11, not only under \"Show more options\"",
            IsChecked = current.ModernMenu && shell.SupportsModernMenu,
            Margin = new Thickness(Spacing.XL, 0, 0, 0),
        };
        var modernSupported = shell.SupportsModernMenu;
        void UpdateModern() => modern.IsEnabled = menu.IsChecked == true && modernSupported;
        menu.IsCheckedChanged += (_, _) => UpdateModern();
        UpdateModern();
        var modernHint = Hint(modernSupported
            ? "Windows 11 only shows packaged apps there, so Semi Coder registers a small package for it."
            : Environment.OSVersion.Version.Build < 22000
                ? "Windows 11 only."
                : "Needs Developer Mode (Settings > System > For developers) until Semi Coder's package is signed.");
        modernHint.Margin = new Thickness(Spacing.XL + 28, 0, 0, 0);

        var git = new CheckBox { Content = "Use Semi Coder as git's editor", IsChecked = current.GitEditor && gitInstalled, IsEnabled = gitInstalled };
        var gitHint = Hint(gitInstalled
            ? "Commit messages open in a tab, and \"git rebase -i\" opens the Interactive Rebase view; git goes on once you close it."
            : "git isn't installed.");

        var body = new StackPanel
        {
            Spacing = Spacing.S,
            Children =
            {
                command,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = Spacing.S,
                    Margin = new Thickness(28, 0, 0, 0),
                    Children = { new TextBlock { Text = "Command name", VerticalAlignment = VerticalAlignment.Center }, name },
                },
                Indented(nameHint),
                Gap(),
                menu,
                modern,
                modernHint,
                Gap(),
                git,
                Indented(gitHint),
            },
        };

        var choices = firstRun
            ? new DialogChoice<bool>[] { new("Skip", false), new("Apply", true, IsPrimary: true) }
            : [new("Cancel", false), new("Apply", true, IsPrimary: true)];
        var apply = await new MessageDialog<bool>(
            firstRun ? "Set Up Semi Coder" : "Semi Coder in Windows",
            "Choose how Semi Coder fits into Windows. You can change this any time: \"Set Up Semi Coder in Windows\" in the command palette.",
            choices, cancelResult: false, body, width: 560).ShowAsync(owner);

        if (!apply && !firstRun)
        {
            return null;
        }

        var options = apply
            ? new ShellOptions(
                command.IsChecked == true,
                string.IsNullOrWhiteSpace(name.Text) ? ShellOptions.DefaultCommandName : name.Text.Trim(),
                menu.IsChecked == true,
                modern.IsChecked == true && modernSupported,
                git.IsChecked == true && gitInstalled)
            : new ShellOptions(false, current.CommandName, false, false, false); // skipped: remembered, so updates add nothing

        try
        {
            // Registering Windows 11's menu starts PowerShell (a few seconds): off the UI thread.
            return await Task.Run(() => shell.Apply(options));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return $"Semi Coder couldn't be set up in Windows: {exception.Message}";
        }
    }

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        Foreground = Palette.TextMuted,
        FontSize = Typography.SmallSize,
        TextWrapping = TextWrapping.Wrap,
    };

    private static Control Indented(Control control)
    {
        control.Margin = new Thickness(28, 0, 0, 0);
        return control;
    }

    private static Control Gap() => new Border { Height = Spacing.XS };
}
