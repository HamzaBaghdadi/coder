using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Coder.App.Controls;
using Coder.App.Services;
using Microsoft.Win32;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// "Set Up Semi Coder" (first start after installing): every choice is a checkbox, the command's name can
    /// be changed (only characters a file name allows), and Apply sets up exactly what was chosen. Uses a
    /// throwaway registry key and folder, never the real PATH or File Explorer menu.
    /// </summary>
    [AvaloniaFact]
    public async Task Set_up_coder_asks_and_applies_the_choices()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows only");
            return;
        }

        var keyPath = $@"Software\CoderTests\{Guid.NewGuid():N}";
        var folder = Directory.CreateTempSubdirectory("coder-setup-").FullName;
        var (window, _) = CreateWindow();
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(keyPath);
            var exe = Path.Combine(folder, "current", "Coder.exe");
            var shell = new ShellIntegration(root, exe, Path.Combine(folder, "bin"), broadcast: false, git: _ => (0, string.Empty));
            window.Show();

            var asked = ShellSetupDialog.ShowAsync(window, shell, firstRun: true);
            Dispatcher.UIThread.RunJobs();
            var dialog = window.GetVisualDescendants().OfType<MessageDialog<bool>>().Single();
            var boxes = dialog.GetVisualDescendants().OfType<CheckBox>().ToList();
            Assert.Equal(4, boxes.Count);
            Assert.Equal([true, true, false, false], boxes.Select(box => box.IsChecked == true)); // command and classic menu by default

            var name = dialog.GetVisualDescendants().OfType<TextBox>().Single();
            name.Text = "my coder!";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("mycoder", name.Text);
            boxes[1].IsChecked = false; // no File Explorer menu
            Dispatcher.UIThread.RunJobs();
            Assert.False(boxes[2].IsEnabled); // Windows 11's menu needs the menu
            Save(window, "windows-setup");

            dialog.GetVisualDescendants().OfType<FlatButton>().Single(button => Equals(button.Content, "Apply")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            var message = await asked;

            Assert.Contains("mycoder .", message, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(folder, "bin", "mycoder.cmd")));
            Assert.Null(root.OpenSubKey(@"Software\Classes\Directory\shell\Coder"));
            Assert.Equal("mycoder", shell.Options.CommandName);
            Assert.False(shell.Options.ExplorerMenu);
        }
        finally
        {
            window.Close();
            Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
            DeleteFolder(folder);
        }
    }
}
