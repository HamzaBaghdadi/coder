using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Coder.App.Controls;
using Coder.App.Workbench;
using Coder.Core.Ai;
using Coder.Core.Files;
using Coder.Core.Git;
using Coder.Presentation.Agent;
using Coder.Presentation.Settings;
using Coder.Presentation.Workbench;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// Every message keeps a snapshot of the code from just before it. From a message: "fork code" puts the
    /// files back (changed ones restored, added ones removed) and can be undone; "fork conversation" starts a new
    /// chat with only what came before, the message ready to edit, and the model sees only that history.
    /// </summary>
    [AvaloniaFact]
    public async Task Chat_forks_code_and_conversation_from_a_message()
    {
        if (!WorkspaceCheckpoints.IsAvailable)
        {
            Assert.Skip("git is not installed.");
        }

        var project = Directory.CreateTempSubdirectory("coder-fork-project-").FullName;
        var data = Directory.CreateTempSubdirectory("coder-fork-data-").FullName;
        using var checkpoints = new WorkspaceCheckpoints(Path.Combine(data, "checkpoints"));
        using var server = new FakeAgentServer([Sse("First answer."), Sse("Second answer."), Sse("Forked answer.")]);
        var settings = new MemorySettingsStore();
        settings.Save(new UserSettings
        {
            AgentProviders = [new AgentProviderSetting { Id = "test", Kind = "openai", Name = "Test AI", BaseUrl = "http://fake/v1" }],
            AgentProvider = "test",
            AgentModel = "test-model",
        });
        var keys = new MemoryApiKeyStore();
        keys.Set("test", "test-key");
        var dialogs = new NoDialogs();
        var workbench = new WorkbenchViewModel(new LocalFileSystem(), dialogs, settings) { IsSecondarySideBarVisible = true };
        var agent = workbench.EnableAgent(new AgentServices(new HttpClient(server), keys, new RecordingCommandRunner())
        {
            History = new ChatHistoryStore(Path.Combine(data, "chats")),
            Checkpoints = checkpoints,
        });
        var window = new MainWindow(workbench) { Width = 1280, Height = 800 };
        // A restore briefly removes files it rewrites: a file missing right then reads as null (a wait keeps waiting).
        string? Read(string name) => File.Exists(Path.Combine(project, name)) ? File.ReadAllText(Path.Combine(project, name)) : null;
        try
        {
            File.WriteAllText(Path.Combine(project, "app.txt"), "one");
            workbench.OpenFolder(project);
            window.Show();
            Dispatcher.UIThread.RunJobs();

            agent.Input = "first";
            await agent.SendAsync();
            File.WriteAllText(Path.Combine(project, "app.txt"), "two"); // what the agent did after "first"
            File.WriteAllText(Path.Combine(project, "added.txt"), "new");
            agent.Input = "second";
            await agent.SendAsync();
            File.WriteAllText(Path.Combine(project, "app.txt"), "three"); // and after "second"

            var messages = agent.Items.OfType<UserMessageItem>().ToList();
            Assert.All(messages, m => Assert.True(m.CanForkCode));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, window.GetVisualDescendants().OfType<FlatButton>().Count(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Fork from this message"));
            Save(window, "chat-fork");

            // Fork code from "second": back to after "first"'s changes; then undo.
            Assert.True(await agent.ForkCodeAsync(messages[1]));
            Assert.Equal("two", Read("app.txt"));
            Assert.Contains(dialogs.Asked, q => q.StartsWith("Put the code back", StringComparison.Ordinal));
            var undo = Assert.IsType<NoticeItem>(agent.Items[^1]);
            Assert.Equal("Undo", undo.ActionLabel);
            undo.RetryCommand!.Execute(null);
            await WaitUntil(() => Read("app.txt") == "three");

            // Fork code from "first": the file added since is gone too.
            Assert.True(await agent.ForkCodeAsync(messages[0]));
            Assert.Equal("one", Read("app.txt"));
            Assert.False(File.Exists(Path.Combine(project, "added.txt")));

            // The snapshots are kept with the saved chat.
            var saved = new ChatHistoryStore(Path.Combine(data, "chats")).Load(agent.ChatId!)!;
            Assert.All(saved.Entries.Where(e => e.Kind == "user"), e => Assert.NotNull(e.Checkpoint));

            // Fork the conversation from "second": only what came before, the message ready to send again.
            var original = agent.ChatId;
            agent.ForkConversation(messages[1]);
            Assert.Null(agent.ChatId);
            Assert.Equal("second", agent.Input);
            Assert.Equal(["first"], agent.Items.OfType<UserMessageItem>().Select(m => m.Text));
            Assert.Contains(agent.Items.OfType<AssistantMessageItem>(), m => m.Text == "First answer.");
            Assert.DoesNotContain(agent.Items.OfType<AssistantMessageItem>(), m => m.Text == "Second answer.");
            Assert.True(agent.Items.OfType<UserMessageItem>().Single().CanForkCode, "the copied message keeps its snapshot");

            agent.Input = "second, differently";
            await agent.SendAsync();
            var sent = server.ChatBodies[^1];
            Assert.Contains("First answer.", sent, StringComparison.Ordinal);
            Assert.DoesNotContain("Second answer.", sent, StringComparison.Ordinal);
            Assert.NotEqual(original, agent.ChatId);
            Assert.EndsWith("(fork)", agent.ChatTitle, StringComparison.Ordinal);
            Assert.NotNull(new ChatHistoryStore(Path.Combine(data, "chats")).Load(original!)); // the original chat is kept
        }
        finally
        {
            window.Close();
            Directory.Delete(project, recursive: true);
            DeleteTree(data);
        }
    }

    /// <summary>The hidden checkpoint repository's object files are read-only; clear that before deleting.</summary>
    private static void DeleteTree(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(folder, recursive: true);
    }
}
