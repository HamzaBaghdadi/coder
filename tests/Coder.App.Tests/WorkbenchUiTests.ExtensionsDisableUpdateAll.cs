using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Coder.App.Controls;
using Coder.App.Theme;
using Coder.App.Workbench;
using Coder.App.Workbench.Agent;
using Coder.Core.Ai;
using Coder.Core.Extensions;
using Coder.Core.Files;
using Coder.Presentation.Agent;
using Coder.Presentation.Workbench;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// "Update All" at the top of the Extensions view updates every extension with a newer version, then goes;
    /// Disable keeps an extension installed but takes its themes away, and Enable brings them back.
    /// </summary>
    [AvaloniaFact]
    public async Task Extensions_update_all_and_disable_and_enable()
    {
        var root = Directory.CreateTempSubdirectory("coder-update-all-").FullName;
        using var http = new HttpClient();
        try
        {
            string Index(string version, params string[] names)
            {
                var entries = names.Select(name =>
                {
                    var package = ThemePackage(root, "acme", name, $"Acme {name}", version);
                    var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package)));
                    return $$"""{ "publisher": "acme", "name": "{{name}}", "displayName": "Acme {{name}}", "version": "{{version}}", "description": "d", "download": "{{Path.GetFileName(package)}}", "sha256": "{{sha}}" }""";
                });
                var path = Path.Combine(root, $"index-{version}.json");
                File.WriteAllText(path, $$"""{ "extensions": [ {{string.Join(", ", entries)}} ] }""");
                return path;
            }

            var store = new ExtensionStore(Path.Combine(root, "installed"), http);
            foreach (var listing in await new CoderRegistrySource(http, Index("1.0.0", "ember", "frost")).SearchAsync(string.Empty, TestContext.Current.CancellationToken))
            {
                await store.InstallAsync(listing, TestContext.Current.CancellationToken);
            }

            var themes = new ThemeCatalog([store.Folder], null, store.IsDisabledFolder);
            var workbench = new WorkbenchViewModel(new LocalFileSystem(), new NoDialogs(), new MemorySettingsStore(), themes: themes,
                extensionStore: store, extensionSources: [new CoderRegistrySource(http, Index("1.1.0", "ember", "frost"))]);
            var window = new MainWindow(workbench) { Width = 1280, Height = 800 };
            window.Show();
            workbench.ShowSideBarView(SideBarView.Extensions);
            await workbench.Extensions.CheckForUpdatesAsync(TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();

            var updateAll = window.GetVisualDescendants().OfType<FlatButton>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Update All Extensions");
            Assert.True(updateAll.IsVisible);
            Assert.Equal("Update All (2)", updateAll.Content);
            Save(window, "extensions-update-all");

            updateAll.Command!.Execute(null);
            await WaitUntil(() => store.Installed().All(e => e.Version == "1.1.0") && !workbench.Extensions.IsUpdatingAll);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, workbench.Extensions.UpdateCount);
            Assert.False(updateAll.IsVisible);

            // Disable: still installed, but its theme leaves the list; Enable brings it back.
            Assert.Contains((await themes.FindAsync()), t => t.Label == "Acme ember");
            var ember = workbench.Extensions.Installed.Single(i => i.Id == "acme.ember");
            ember.ToggleEnabled.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(store.IsDisabled("acme.ember"));
            Assert.Equal(2, store.Installed().Count);
            Assert.DoesNotContain(store.Enabled(), e => e.Id == "acme.ember");
            Assert.DoesNotContain((await themes.FindAsync()), t => t.Label == "Acme ember");
            var row = workbench.Extensions.Installed.Single(i => i.Id == "acme.ember");
            Assert.True(row.IsDisabled);
            Assert.Contains("disabled", row.Details, StringComparison.Ordinal);
            Assert.Single(window.GetVisualDescendants().OfType<FlatButton>(), b => Avalonia.Automation.AutomationProperties.GetName(b) == "Enable Acme ember");
            Save(window, "extensions-disabled");

            // Remembered by a new store on the same folder (the next start).
            Assert.True(new ExtensionStore(store.Folder, http).IsDisabled("acme.ember"));

            row.ToggleEnabled.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(store.IsDisabled("acme.ember"));
            Assert.Contains((await themes.FindAsync()), t => t.Label == "Acme ember");
            window.Close();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>An extension agent's chat shows that agent's own icon when empty, not Coder's sparkle.</summary>
    [AvaloniaFact]
    public void An_agent_chat_shows_the_agents_own_icon()
    {
        var folder = Directory.CreateTempSubdirectory("coder-agent-icon-").FullName;
        try
        {
            var icon = Path.Combine(folder, "icon.png");
            SavePng(icon);
            var workbench = new WorkbenchViewModel(new LocalFileSystem(), new NoDialogs(), new MemorySettingsStore());
            workbench.EnableAgent(new AgentServices(new HttpClient(), new MemoryApiKeyStore(), new RecordingCommandRunner()));
            var chat = workbench.AgentChat(new ExtensionSideBarView("claude.chat", "Claude Code", "anthropic.claude", () => Task.CompletedTask) { AgentId = "claude", IconPath = icon })!;
            Assert.Equal(icon, chat.Options.IconPath);

            var window = new Window { Width = 400, Height = 600, Content = new AgentView(chat, workbench) };
            window.Show();
            for (var i = 0; i < 20 && !window.GetVisualDescendants().OfType<Image>().Any(); i++)
            {
                Thread.Sleep(25);
                Dispatcher.UIThread.RunJobs();
            }

            Assert.NotEmpty(window.GetVisualDescendants().OfType<Image>()); // the icon, loaded from the extension's file
            window.Close();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
