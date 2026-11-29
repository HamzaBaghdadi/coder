using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Coder.App.Theme;
using Coder.App.Workbench;
using Coder.Core.Extensions;
using Coder.Core.Files;
using Coder.Presentation.Workbench;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// The Extensions view lists what a registry offers; Install downloads and verifies it, moves it to
    /// Installed and offers its themes; picking one applies it; Uninstall removes it again.
    /// </summary>
    [AvaloniaFact]
    public async Task Extensions_view_installs_a_theme_applies_it_and_uninstalls_it()
    {
        var root = Directory.CreateTempSubdirectory("coder-store-").FullName;
        using var http = new HttpClient();
        try
        {
            var package = ThemePackage(root, "acme", "ember", "Acme Ember");
            var sha = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(package, TestContext.Current.CancellationToken)));
            var index = Path.Combine(root, "index.json");
            await File.WriteAllTextAsync(index, $$"""{ "extensions": [ { "publisher": "acme", "name": "ember", "displayName": "Acme Ember", "version": "1.0.0", "description": "Warm dark colors", "download": "{{Path.GetFileName(package)}}", "sha256": "{{sha}}", "downloads": 1200 } ] }""", TestContext.Current.CancellationToken);

            var store = new ExtensionStore(Path.Combine(root, "installed"), http);
            var themes = new ThemeCatalog([store.Folder], null);
            var workbench = new WorkbenchViewModel(new LocalFileSystem(), new NoDialogs(), new MemorySettingsStore(), themes: themes,
                extensionStore: store, extensionSources: [new CoderRegistrySource(http, index)]);
            var window = new MainWindow(workbench) { Width = 1280, Height = 800 };
            window.Show();

            Button(window, "Extensions (Ctrl+Shift+X)").Command!.Execute(null);
            await WaitUntil(() => workbench.Extensions.Results.Count == 1, () => workbench.Extensions.Message);
            Assert.True(window.GetVisualDescendants().OfType<ExtensionsView>().Single().IsEffectivelyVisible);
            Save(window, "extensions-marketplace");

            Button(window, "Install Acme Ember").Command!.Execute(null);
            await WaitUntil(() => workbench.Extensions.Installed.Count == 1 && workbench.Palette.IsOpen, () => workbench.Extensions.Message);
            Assert.Empty(workbench.Extensions.Results);

            // The picker offers just this extension's theme; choosing it applies it.
            var choice = Assert.Single(workbench.Palette.Items);
            Assert.Equal("Acme Ember", choice.Label);
            await choice.Accept();
            Assert.Equal("vscode:acme.ember/Acme Ember", workbench.ColorTheme);
            workbench.Palette.Close();
            Dispatcher.UIThread.RunJobs();
            Save(window, "extensions-installed");

            Button(window, "Uninstall Acme Ember").Command!.Execute(null);
            await WaitUntil(() => workbench.Extensions.Installed.Count == 0 && workbench.Extensions.Results.Count == 1);
            Assert.Empty(store.Installed());
            window.Close();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// A newer version in the marketplace: the installed row offers "Update to v1.1.0", the Extensions icon counts it,
    /// and updating installs it in place (no uninstall). A listing's README shows before it is installed.
    /// </summary>
    [AvaloniaFact]
    public async Task Extensions_offer_updates_and_show_readmes_before_install()
    {
        var root = Directory.CreateTempSubdirectory("coder-store-update-").FullName;
        using var http = new HttpClient();
        try
        {
            var index = Path.Combine(root, "index.json");
            async Task Publish(string version)
            {
                var package = ThemePackage(root, "acme", "ember", "Acme Ember", version);
                var sha = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(package, TestContext.Current.CancellationToken)));
                await File.WriteAllTextAsync(index, $$"""
                    { "extensions": [ { "publisher": "acme", "name": "ember", "displayName": "Acme Ember", "version": "{{version}}", "description": "Warm dark colors",
                      "download": "{{Path.GetFileName(package)}}", "sha256": "{{sha}}", "readme": "ember-README.md" } ] }
                    """, TestContext.Current.CancellationToken);
            }

            await File.WriteAllTextAsync(Path.Combine(root, "ember-README.md"), "# Acme Ember\n\nWarm colors.", TestContext.Current.CancellationToken);
            await Publish("1.0.0");
            var store = new ExtensionStore(Path.Combine(root, "installed"), http);
            var workbench = new WorkbenchViewModel(new LocalFileSystem(), new NoDialogs(), new MemorySettingsStore(), themes: new ThemeCatalog([store.Folder], null),
                extensionStore: store, extensionSources: [new CoderRegistrySource(http, index, cacheLifetime: TimeSpan.Zero)]);
            var window = new MainWindow(workbench) { Width = 1280, Height = 800 };
            window.Show();
            var extensions = workbench.Extensions;
            Button(window, "Extensions (Ctrl+Shift+X)").Command!.Execute(null);
            await WaitUntil(() => extensions.Results.Count == 1, () => extensions.Message);

            // The README, before installing.
            Assert.Equal("# Acme Ember\n\nWarm colors.", await extensions.LoadReadmeAsync(extensions.Results[0]));

            Button(window, "Install Acme Ember").Command!.Execute(null);
            await WaitUntil(() => extensions.Installed.Count == 1);
            workbench.Palette.Close();
            await extensions.CheckForUpdatesAsync(TestContext.Current.CancellationToken);
            Assert.False(extensions.Installed[0].HasUpdate);
            Assert.Equal(0, extensions.UpdateCount);

            // 1.1.0 is published: an Update button and a badge.
            await Publish("1.1.0");
            await extensions.CheckForUpdatesAsync(TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            var row = Assert.Single(extensions.Installed);
            Assert.True(row.HasUpdate);
            Assert.Equal("1.1.0", row.UpdateVersion);
            Assert.Equal(1, extensions.UpdateCount);
            Assert.Contains("v1.1.0 available", row.Details, StringComparison.Ordinal);
            Save(window, "extensions-update");

            Button(window, "Update Acme Ember").Command!.Execute(null);
            await WaitUntil(() => store.Find("acme.ember")?.Version == "1.1.0" && extensions.UpdateCount == 0, () => extensions.Message);
            Assert.False(Assert.Single(extensions.Installed).HasUpdate);
            Assert.Single(Directory.GetDirectories(store.Folder), d => !Path.GetFileName(d).StartsWith('.')); // replaced, not side by side
            window.Close();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A .vsix-layout package with one dark theme.</summary>
    private static string ThemePackage(string folder, string publisher, string name, string label, string version = "1.0.0")
    {
        var path = Path.Combine(folder, $"{publisher}.{name}-{version}.vsix");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Write(string entry, string content)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open(), new UTF8Encoding(false));
            writer.Write(content);
        }

        Write("extension/package.json", $$"""
            { "publisher": "{{publisher}}", "name": "{{name}}", "version": "{{version}}", "displayName": "{{label}}",
              "contributes": { "themes": [ { "label": "{{label}}", "uiTheme": "vs-dark", "path": "./theme.json" } ] } }
            """);
        Write("extension/theme.json", """{ "type": "dark", "colors": { "editor.background": "#1a1210", "foreground": "#f0d8c8" }, "tokenColors": [] }""");
        return path;
    }
}
