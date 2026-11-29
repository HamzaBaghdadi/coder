using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Coder.App.Workbench;
using Coder.App.Theme;
using Coder.App.Workbench.Agent;
using Coder.Core.Acp;
using Coder.Core.Ai;
using Coder.Core.Files;
using Coder.Core.Lsp;
using Coder.Presentation.Agent;
using Coder.Presentation.Settings;
using Coder.Presentation.Workbench;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>
    /// Coder Agent keeps its chats: a chat is saved as it goes, New Chat starts another, the history page lists
    /// both (newest first) and opening the first brings back its messages and its conversation, which goes on
    /// where it was (the model sees the earlier messages). Deleting a chat removes it from the list.
    /// </summary>
    [AvaloniaFact]
    public async Task Coder_agent_saves_chats_and_opens_them_again_from_the_history()
    {
        var chats = Directory.CreateTempSubdirectory("coder-history-ui-").FullName;
        using var server = new FakeAgentServer([Sse("First answer."), Sse("Second answer."), Sse("Third answer.")]);
        var settings = new MemorySettingsStore();
        settings.Save(new UserSettings
        {
            AgentProviders = [new AgentProviderSetting { Id = "test", Kind = "openai", Name = "Test AI", BaseUrl = "http://fake/v1" }],
            AgentProvider = "test",
            AgentModel = "test-model",
        });
        var keys = new MemoryApiKeyStore();
        keys.Set("test", "test-key");
        var workbench = new WorkbenchViewModel(new LocalFileSystem(), new NoDialogs(), settings) { IsSecondarySideBarVisible = true };
        var agent = workbench.EnableAgent(new AgentServices(new HttpClient(server), keys, new RecordingCommandRunner()) { History = new ChatHistoryStore(chats) });
        var window = new MainWindow(workbench) { Width = 1280, Height = 800 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            agent.Input = "What is first?";
            await agent.SendAsync();
            Assert.Equal("What is first?", agent.ChatTitle);
            var firstId = agent.ChatId!;

            agent.NewChat();
            Assert.Empty(agent.Items);
            Assert.Equal(string.Empty, agent.ChatTitle);
            agent.Input = "Something else";
            await agent.SendAsync();

            VisibleButton(window, "Chat History").Command!.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(agent.IsHistoryOpen);
            Assert.True(window.GetVisualDescendants().OfType<AgentHistoryView>().Single().IsEffectivelyVisible);
            Assert.Equal(["Today", "Something else", "What is first?"], agent.HistoryRows.Select(r => r.Label));
            Assert.True(agent.HistoryRows[1].IsCurrent);
            Save(window, "agent-history");

            agent.HistoryFilter = "first";
            Assert.Equal(["Today", "What is first?"], agent.HistoryRows.Select(r => r.Label));

            agent.HistoryRows[1].OpenCommand!.Execute(null);
            Assert.False(agent.IsHistoryOpen);
            Assert.Equal(firstId, agent.ChatId);
            Assert.Equal(["What is first?", "First answer."], agent.Items.Select(i => i switch
            {
                UserMessageItem u => u.Text,
                AssistantMessageItem a => a.Text,
                _ => i.GetType().Name,
            }));

            // It goes on where it was: the model gets the earlier messages too.
            agent.Input = "And then?";
            await agent.SendAsync();
            var body = server.ChatBodies.Last();
            Assert.Contains("What is first?", body, StringComparison.Ordinal);
            Assert.Contains("First answer.", body, StringComparison.Ordinal);
            Assert.DoesNotContain("Something else", body, StringComparison.Ordinal);
            Assert.Equal("Third answer.", agent.Items.OfType<AssistantMessageItem>().Last().Text);

            agent.IsHistoryOpen = true;
            Assert.Equal("What is first?", agent.HistoryRows[1].Label); // just used: newest
            agent.HistoryRows.Single(r => r.Label == "Something else").DeleteCommand!.Execute(null);
            Assert.Equal(["Today", "What is first?"], agent.HistoryRows.Select(r => r.Label));
        }
        finally
        {
            window.Close();
            Directory.Delete(chats, recursive: true);
        }
    }

    /// <summary>
    /// An extension's <c>"type": "agent"</c> view is Coder's chat in its tab, talking only to its agent (no model
    /// picker, no providers), with its own history. A chat opened from the history continues the agent's session
    /// (<c>session/load</c>) instead of starting a new one.
    /// </summary>
    [AvaloniaFact]
    public async Task An_agent_view_is_a_chat_with_its_own_history_that_resumes_sessions()
    {
        var chats = Directory.CreateTempSubdirectory("coder-agent-view-").FullName;
        using var fake = new EchoAcpAgent();
        var workbench = new WorkbenchViewModel(new LocalFileSystem(), new NoDialogs(), new MemorySettingsStore()) { IsSecondarySideBarVisible = true };
        workbench.AgentServers.Add(new AgentServer("acme.agent", "Acme Agent", "acme.exe", ["--acp"], "Acme Tools"));
        var coderAgent = workbench.EnableAgent(new AgentServices(new HttpClient(), new MemoryApiKeyStore(), new RecordingCommandRunner())
        {
            StartAgent = (_, _, host) => AcpClient.Connect(fake.ClientInput, fake.ClientOutput, host),
            History = new ChatHistoryStore(chats),
        });
        workbench.SecondaryViews.Add(new ExtensionSideBarView("acme.view", "Acme", "acme.tools", () => throw new InvalidOperationException("a chat view runs no command")) { AgentId = "acme.agent" });
        var window = new MainWindow(workbench) { Width = 1280, Height = 800 };
        try
        {
            window.Show();
            workbench.ShowSecondaryView("acme.view");
            Dispatcher.UIThread.RunJobs();

            var chatView = window.GetVisualDescendants().OfType<AgentView>().Single(v => v.IsEffectivelyVisible);
            var chat = workbench.SecondaryViews.Single().Chat!;
            Assert.True(chat.IsLockedToAgent);
            Assert.Equal("Acme Agent", chat.ModelLabel);
            Assert.DoesNotContain(chatView.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == "Providers and API Keys");
            Assert.Equal("Ask Acme… Drop files or paste images", chatView.Input.PlaceholderText);
            Save(window, "agent-view-empty");

            chat.Input = "Hello";
            await chat.SendAsync();
            Assert.Equal("You said: Hello", chat.Items.OfType<AssistantMessageItem>().Single().Text);
            var savedId = chat.ChatId!;

            chat.NewChat();
            chat.Input = "Another";
            await chat.SendAsync();
            Assert.Equal(2, fake.Sessions);

            chat.IsHistoryOpen = true;
            Assert.Equal(["Today", "Another", "Hello"], chat.HistoryRows.Select(r => r.Label));
            coderAgent.IsHistoryOpen = true;
            Assert.Empty(coderAgent.HistoryRows); // Coder Agent's history is its own

            Assert.True(chat.OpenChat(savedId));
            Assert.Equal("You said: Hello", chat.Items.OfType<AssistantMessageItem>().Single().Text);
            chat.Input = "Still there?";
            await chat.SendAsync();
            Assert.Equal(["s1"], fake.Loaded); // the saved session goes on
            Assert.Equal(2, fake.Sessions);
            Assert.Equal("s1", fake.LastSession);
            Assert.DoesNotContain(chat.Items.OfType<NoticeItem>(), n => n.Text.Contains("new session", StringComparison.Ordinal));
            Assert.Equal("You said: Still there?", chat.Items.OfType<AssistantMessageItem>().Last().Text);

            // The model picker and SelectModel don't change who it talks to.
            chat.SelectModel("test", "x");
            Assert.Equal("agent:acme.agent", chat.ProviderId);
        }
        finally
        {
            window.Close();
            Directory.Delete(chats, recursive: true);
        }
    }

    /// <summary>
    /// An agent's chat opens its session when shown, so its models, modes and commands are there before the first
    /// message: the model and mode buttons pick among the agent's own (the choice carries to the next chat), typing
    /// "/" lists its commands and the chat's own (Tab completes; /clear starts a new chat), and the context ring
    /// shows how full the context is, amber when nearly full, with the cost in its tooltip.
    /// </summary>
    [AvaloniaFact]
    public async Task An_agent_chat_offers_models_modes_commands_and_shows_its_context()
    {
        var chats = Directory.CreateTempSubdirectory("coder-agent-options-").FullName;
        using var fake = new EchoAcpAgent { Rich = true };
        var workbench = new WorkbenchViewModel(new LocalFileSystem(), new NoDialogs(), new MemorySettingsStore()) { IsSecondarySideBarVisible = true };
        workbench.AgentServers.Add(new AgentServer("acme.agent", "Acme Agent", "acme.exe", ["--acp"], "Acme Tools"));
        workbench.EnableAgent(new AgentServices(new HttpClient(), new MemoryApiKeyStore(), new RecordingCommandRunner())
        {
            StartAgent = (_, _, host) => AcpClient.Connect(fake.ClientInput, fake.ClientOutput, host),
            History = new ChatHistoryStore(chats),
        });
        workbench.SecondaryViews.Add(new ExtensionSideBarView("acme.view", "Acme", "acme.tools", () => Task.CompletedTask) { AgentId = "acme.agent" });
        var window = new MainWindow(workbench) { Width = 1280, Height = 800 };
        try
        {
            window.Show();
            workbench.ShowSecondaryView("acme.view");
            var chat = workbench.SecondaryViews.Single().Chat!;
            await WaitUntil(() => chat.HasAgentModels && chat.HasAgentModes);
            Assert.Equal(1, fake.Sessions); // opened when shown, before any message
            Assert.Equal(("Default", "Ask before edits"), (chat.ModelLabel, chat.ModeLabel));
            Dispatcher.UIThread.RunJobs();
            Assert.True(VisibleButton(window, "Pick Mode").IsEffectivelyVisible);

            // The pickers list the agent's own; picking switches the session.
            chat.PickModelCommand.Execute(null);
            Assert.Equal(["Default", "Big Model"], workbench.Palette.Items.Select(i => i.Label));
            await workbench.Palette.AcceptAsync(workbench.Palette.Items.Single(i => i.Label == "Big Model"));
            chat.PickAgentMode();
            await workbench.Palette.AcceptAsync(workbench.Palette.Items.Single(i => i.Label == "Edit automatically"));
            await WaitUntil(() => fake.Calls.Count == 2);
            Assert.Equal(["model s1 big", "mode s1 auto"], fake.Calls);
            Assert.Equal(("Big Model", "Edit automatically"), (chat.ModelLabel, chat.ModeLabel));

            // "/" lists the commands; Tab takes the highlighted one.
            chat.Input = "/";
            Assert.Equal(["/clear", "/history", "/compact", "/review"], chat.SlashSuggestions.Select(s => s.Label));
            chat.Input = "/rev";
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(window.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("slash-popup") && b.IsEffectivelyVisible);
            Save(window, "agent-slash-commands");
            var view = window.GetVisualDescendants().OfType<AgentView>().Single(v => v.IsEffectivelyVisible);
            view.Input.Focus();
            window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Tab, Avalonia.Input.RawInputModifiers.None);
            Assert.Equal("/review ", chat.Input);
            Assert.False(chat.HasSlashSuggestions);

            // The agent's commands go to it as they are.
            chat.Input = "/compact";
            await chat.SendAsync();
            Assert.Equal("/compact", fake.Prompts.Last());

            // Usage: the ring fills, amber from 80%, with the tokens and the cost in its tooltip.
            await WaitUntil(() => chat.HasContextUsage);
            Assert.Equal(0.85, chat.ContextFraction, 2);
            Assert.Contains("170K of 200K tokens (85", chat.ContextText, StringComparison.Ordinal);
            Assert.Contains("$0.42", chat.ContextText, StringComparison.Ordinal);
            Dispatcher.UIThread.RunJobs();
            var ring = window.GetVisualDescendants().OfType<Panel>().Single(p => Avalonia.Automation.AutomationProperties.GetName(p) == "Context Usage" && p.IsEffectivelyVisible);
            Assert.Equal(Palette.Warning, ring.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Arc>().Single().Stroke);
            Save(window, "agent-context-ring");

            // /clear is the chat's own: a new chat, whose session gets the same model and mode.
            chat.Input = "/clear";
            await chat.SendAsync();
            Assert.Empty(chat.Items);
            Assert.False(chat.HasContextUsage);
            await WaitUntil(() => fake.Calls.Count == 4);
            Assert.Equal(["mode s2 auto", "model s2 big"], fake.Calls.Skip(2));
        }
        finally
        {
            window.Close();
            Directory.Delete(chats, recursive: true);
        }
    }

    /// <summary>
    /// The chat's maximize button makes the secondary side bar fill the window (the editors and the side bar hidden);
    /// pressing it again, opening a file, or hiding the side bar puts the layout back.
    /// </summary>
    [AvaloniaFact]
    public async Task The_chat_maximizes_to_fill_the_window_and_restores()
    {
        var folder = Directory.CreateTempSubdirectory("coder-maximize-").FullName;
        var file = Path.Combine(folder, "a.txt");
        await File.WriteAllTextAsync(file, "hello\n", TestContext.Current.CancellationToken);
        var workbench = new WorkbenchViewModel(new LocalFileSystem(), new NoDialogs(), new MemorySettingsStore()) { IsSecondarySideBarVisible = true };
        workbench.EnableAgent(new AgentServices(new HttpClient(), new MemoryApiKeyStore(), new RecordingCommandRunner()));
        var window = new MainWindow(workbench) { Width = 1280, Height = 800 };
        try
        {
            workbench.OpenFolder(folder);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var chat = window.GetVisualDescendants().OfType<AgentView>().Single();
            var normalWidth = chat.Bounds.Width;
            Assert.InRange(normalWidth, 200, 600);

            VisibleButton(window, "Maximize Chat").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(workbench.IsSecondarySideBarMaximized);
            Assert.True(chat.Bounds.Width > 1000, $"maximized width {chat.Bounds.Width}");
            Assert.False(window.GetVisualDescendants().OfType<EditorArea>().Single().IsEffectivelyVisible);
            Assert.False(window.GetVisualDescendants().OfType<SideBar>().Single().IsEffectivelyVisible);
            Save(window, "agent-maximized");

            VisibleButton(window, "Restore Chat").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(workbench.IsSecondarySideBarMaximized);
            Assert.Equal(normalWidth, chat.Bounds.Width, 1);
            Assert.True(window.GetVisualDescendants().OfType<EditorArea>().Single().IsEffectivelyVisible);

            // Opening a file brings the editors back; so does hiding the side bar.
            workbench.IsSecondarySideBarMaximized = true;
            await workbench.OpenFileAsync(file);
            Assert.False(workbench.IsSecondarySideBarMaximized);
            workbench.IsSecondarySideBarMaximized = true;
            workbench.IsSecondarySideBarVisible = false;
            Assert.False(workbench.IsSecondarySideBarMaximized);
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>An agent over ACP that answers "You said: …", can load sessions, and records what it was asked.</summary>
    private sealed class EchoAcpAgent : IDisposable
    {
        private readonly Pipe _toClient = new();
        private readonly Pipe _fromClient = new();
        private readonly JsonRpcConnection _connection;

        public EchoAcpAgent()
        {
            ClientInput = _toClient;
            ClientOutput = _fromClient;
            _connection = new JsonRpcConnection(_fromClient, _toClient, JsonRpcFraming.NewlineDelimited);
            _connection.OnRequest("initialize", _ => JsonNode.Parse("""{"protocolVersion":1,"agentCapabilities":{"loadSession":true}}"""));
            _connection.OnRequest("session/new", _ =>
            {
                var id = $"s{++Sessions}";
                if (!Rich)
                {
                    return new JsonObject { ["sessionId"] = id };
                }

                var commands = new JsonObject
                {
                    ["sessionUpdate"] = "available_commands_update",
                    ["availableCommands"] = JsonNode.Parse("""[{"name":"compact","description":"Summarize the conversation"},{"name":"review","description":"Review a pull request","input":{"hint":"<pr>"}}]"""),
                };
                _connection.Notify("session/update", new JsonObject { ["sessionId"] = id, ["update"] = commands });
                return new JsonObject
                {
                    ["sessionId"] = id,
                    ["modes"] = JsonNode.Parse("""{"currentModeId":"ask","availableModes":[{"id":"ask","name":"Ask before edits"},{"id":"auto","name":"Edit automatically"}]}"""),
                    ["models"] = JsonNode.Parse("""{"currentModelId":"default","availableModels":[{"modelId":"default","name":"Default"},{"modelId":"big","name":"Big Model"}]}"""),
                };
            });
            _connection.OnRequest("session/set_mode", p =>
            {
                Calls.Add($"mode {p.GetProperty("sessionId").GetString()} {p.GetProperty("modeId").GetString()}");
                return new JsonObject();
            });
            _connection.OnRequest("session/set_model", p =>
            {
                Calls.Add($"model {p.GetProperty("sessionId").GetString()} {p.GetProperty("modelId").GetString()}");
                return new JsonObject();
            });
            _connection.OnRequest("session/load", p =>
            {
                Loaded.Add(p.GetProperty("sessionId").GetString()!);
                return new JsonObject();
            });
            _connection.OnRequest("session/prompt", p =>
            {
                LastSession = p.GetProperty("sessionId").GetString();
                var text = p.GetProperty("prompt")[0].GetProperty("text").GetString();
                var update = new JsonObject { ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JsonObject { ["type"] = "text", ["text"] = $"You said: {text}" } };
                _connection.Notify("session/update", new JsonObject { ["sessionId"] = LastSession, ["update"] = update });
                Prompts.Add(text!);
                if (Rich)
                {
                    var usage = JsonNode.Parse("""{"sessionUpdate":"usage_update","used":170000,"size":200000,"cost":{"amount":0.42,"currency":"USD"}}""");
                    _connection.Notify("session/update", new JsonObject { ["sessionId"] = LastSession, ["update"] = usage });
                }

                return new JsonObject { ["stopReason"] = "end_turn" };
            });
            _connection.Start();
        }

        public Stream ClientInput { get; }

        public Stream ClientOutput { get; }

        public int Sessions { get; private set; }

        public List<string> Loaded { get; } = [];

        public string? LastSession { get; private set; }

        /// <summary>Offers modes, models and commands, and reports usage after each turn.</summary>
        public bool Rich { get; init; }

        /// <summary>set_mode and set_model calls, as "mode s1 auto".</summary>
        public List<string> Calls { get; } = [];

        public List<string> Prompts { get; } = [];

        public void Dispose()
        {
            _connection.Dispose();
            _toClient.Dispose();
            _fromClient.Dispose();
        }
    }
}
