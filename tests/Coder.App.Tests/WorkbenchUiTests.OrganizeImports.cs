using Avalonia.Headless.XUnit;
using Coder.App.Workbench;
using Coder.Core.Files;
using Coder.Core.Lsp;
using Coder.Presentation.Commands;
using Coder.Presentation.Workbench;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>Organize Imports (Shift+Alt+O) with the real TypeScript server: imports sorted the way the server does it.</summary>
    [AvaloniaFact]
    public async Task Organize_imports_sorts_imports_with_the_language_server()
    {
        var managed = new ManagedServers([], TestServersFolder);
        if (!managed.CanInstall && managed.Find(ManagedTools.TypeScriptServer) is null)
        {
            Assert.Skip("Node.js and npm are needed to install the TypeScript language server.");
            return;
        }

        var folder = Directory.CreateTempSubdirectory("coder-organize-").FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "tsconfig.json"), "{ \"compilerOptions\": { \"strict\": true } }\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "lib.ts"), "export const alpha = 1;\nexport const beta = 2;\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "other.ts"), "export const unused = 3;\n", TestContext.Current.CancellationToken);
        var main = Path.Combine(folder, "main.ts");
        await File.WriteAllTextAsync(main, "import { unused } from './other';\nimport { beta, alpha } from './lib';\n\nconsole.log(alpha, beta);\n", TestContext.Current.CancellationToken);
        var workbench = new WorkbenchViewModel(new LocalFileSystem(), new NoDialogs(), new MemorySettingsStore(), new ProcessLanguageServerLauncher(managed), managed: managed);
        var window = new MainWindow(workbench) { Width = 1280, Height = 800 };
        try
        {
            workbench.OpenFolder(folder);
            window.Show();
            await workbench.OpenFileAsync(main);
            var tab = workbench.Editors.ActiveEditor!;
            await WaitUntil(() => workbench.Languages.Supports(tab, c => c.HasCodeActions), () => workbench.Languages.StatusText, seconds: 120);

            var organize = workbench.Commands.Get(CommandIds.OrganizeImports);
            Assert.Equal("Ctrl+Shift+O", organize.KeyBinding);
            Assert.Equal(["Shift+Alt+O"], organize.AlternateKeyBindings);
            await WaitUntil(() =>
            {
                _ = workbench.Commands.ExecuteAsync(CommandIds.OrganizeImports);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                return tab.Document.GetText().StartsWith("import { alpha, beta } from './lib';", StringComparison.Ordinal);
            }, () => tab.Document.GetText() + " | " + workbench.StatusBar.Message, seconds: 60);

            Assert.Contains("import { unused } from './other';", tab.Document.GetText(), StringComparison.Ordinal); // TypeScript decides what is unused; this version keeps it
        }
        finally
        {
            window.Close();
            DeleteFolder(folder);
        }
    }
}
