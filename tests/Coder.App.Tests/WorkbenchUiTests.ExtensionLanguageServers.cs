using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Coder.App.Workbench;
using Coder.Core.Extensions;
using Coder.Core.Files;
using Coder.Core.Lsp;
using Coder.Presentation.Workbench;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// An extension's language server (<c>coder.languageServers</c>, like Angular's): after the user allows it, it
    /// runs beside a file's main server in the projects it is for (and not in others), from the extension's own
    /// folder, with <c>${projectRoot}</c> and <c>${serverHome}</c> filled in, and its completions join the list.
    /// </summary>
    [AvaloniaFact]
    public async Task Extension_language_servers_run_beside_the_main_server_in_their_projects()
    {
        if (ExecutableLocator.Find("node") is null)
        {
            Assert.Skip("Node.js is needed to run the extension's language server.");
            return;
        }

        var root = Directory.CreateTempSubdirectory("coder-ext-lsp-").FullName;
        using var http = new HttpClient();
        try
        {
            var store = new ExtensionStore(Path.Combine(root, "installed"), http);
            var extension = Path.Combine(store.Folder, "acme.ng-1.0.0");
            var serverHome = Path.Combine(extension, "server"); // shipped in the package: no npm install
            Directory.CreateDirectory(Path.Combine(serverHome, "node_modules", "fake-ng"));
            await File.WriteAllTextAsync(Path.Combine(serverHome, "node_modules", "fake-ng", "server.js"), FakeLanguageServer, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(extension, "package.json"), """
                { "publisher": "acme", "name": "ng", "version": "1.0.0", "displayName": "Acme NG",
                  "coder": { "languageServers": [ {
                    "name": "Fake NG", "languages": ["html"], "npm": ["fake-ng@1.0.0"], "script": "fake-ng/server.js",
                    "args": ["--root", "${projectRoot}", "--home", "${serverHome}"],
                    "rootMarkers": ["ng.json"], "activation": { "files": ["ng.json"], "dependencies": ["@acme/ng"] } } ] } }
                """, TestContext.Current.CancellationToken);

            var project = Directory.CreateDirectory(Path.Combine(root, "work", "app")).FullName;
            await File.WriteAllTextAsync(Path.Combine(project, "ng.json"), "{}", TestContext.Current.CancellationToken);
            var page = Path.Combine(project, "page.html");
            await File.WriteAllTextAsync(page, "<p>{{ x }}</p>\n", TestContext.Current.CancellationToken);
            var other = Directory.CreateDirectory(Path.Combine(root, "work", "plain")).FullName;
            var plainPage = Path.Combine(other, "index.html");
            await File.WriteAllTextAsync(plainPage, "<p>plain</p>\n", TestContext.Current.CancellationToken);

            var dialogs = new NoDialogs();
            var workbench = new WorkbenchViewModel(new LocalFileSystem(), dialogs, new MemorySettingsStore(), new ProcessLanguageServerLauncher(), extensionStore: store);
            var window = new MainWindow(workbench) { Width = 1280, Height = 800 };
            workbench.OpenFolder(Path.Combine(root, "work"));
            window.Show();
            var host = workbench.EnableExtensionHost(new FakeLauncher());
            await host.StartAsync();
            Assert.Equal(["Allow Acme NG to run on this computer?"], dialogs.Asked); // a language server runs code: consent first
            Assert.Single(host.LanguageServers);

            // In its project: it starts, and its completions (with the filled-in arguments) are in the list.
            await workbench.OpenFileAsync(page);
            var tab = workbench.Editors.ActiveEditor!;
            IReadOnlyList<CompletionItem> items = [];
            await WaitUntil(() =>
            {
                Dispatcher.UIThread.RunJobs();
                var task = workbench.Languages.CompleteAsync(tab, 6, null, CancellationToken.None);
                while (!task.IsCompleted)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(20);
                }

                items = task.Result?.Items ?? [];
                return items.Any(i => i.Label == "fromFakeNg");
            }, () => $"servers: {string.Join(", ", workbench.Languages.ServerStates)}; items: {string.Join(", ", items.Select(i => i.Label))}", seconds: 30);
            Assert.Contains(items, i => i.Label == "root=" + project);
            Assert.Contains(items, i => i.Label == "home=" + serverHome);

            // Not in a project it isn't for.
            await workbench.OpenFileAsync(plainPage);
            var plain = workbench.Editors.ActiveEditor!;
            var plainTask = workbench.Languages.CompleteAsync(plain, 3, null, CancellationToken.None);
            while (!plainTask.IsCompleted)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(20);
            }

            Assert.DoesNotContain(plainTask.Result?.Items ?? [], i => i.Label == "fromFakeNg");
            Assert.Single(workbench.Languages.ServerStates, s => s.StartsWith("Fake NG", StringComparison.Ordinal));

            // Uninstalled: it stops and is gone.
            await store.UninstallAsync("acme.ng");
            await WaitUntil(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return host.LanguageServers.Count == 0 && !workbench.Languages.ServerStates.Any(s => s.StartsWith("Fake NG: running", StringComparison.Ordinal));
            }, () => string.Join(", ", workbench.Languages.ServerStates));
            await workbench.DisposeAsync();
            window.Close();
        }
        finally
        {
            DeleteEventually(root);
        }
    }

    /// <summary>A minimal language server: completions that report the arguments it was started with.</summary>
    private const string FakeLanguageServer = """
        const args = process.argv.slice(2);
        const arg = name => args[args.indexOf(name) + 1];
        let buffer = Buffer.alloc(0);
        process.stdin.on('data', chunk => {
          buffer = Buffer.concat([buffer, chunk]);
          for (;;) {
            const head = buffer.indexOf('\r\n\r\n');
            if (head < 0) return;
            const length = +/Content-Length: (\d+)/i.exec(buffer.subarray(0, head).toString())[1];
            if (buffer.length < head + 4 + length) return;
            const message = JSON.parse(buffer.subarray(head + 4, head + 4 + length).toString());
            buffer = buffer.subarray(head + 4 + length);
            handle(message);
          }
        });
        function send(message) {
          const text = JSON.stringify(message);
          process.stdout.write('Content-Length: ' + Buffer.byteLength(text) + '\r\n\r\n' + text);
        }
        function handle(message) {
          if (message.method === 'exit') process.exit(0);
          if (message.id === undefined || !message.method) return;
          const result =
            message.method === 'initialize' ? { capabilities: { textDocumentSync: 1, completionProvider: {} } } :
            message.method === 'textDocument/completion' ? { isIncomplete: false, items: [
              { label: 'fromFakeNg' }, { label: 'root=' + arg('--root') }, { label: 'home=' + arg('--home') }] } :
            null;
          send({ jsonrpc: '2.0', id: message.id, result });
        }
        """;
}
