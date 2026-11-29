using Coder.Core.Ai;

namespace Coder.Core.Tests;

public sealed class ChatHistoryTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("coder-chats-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>A chat saves and loads whole (entries, conversation, session), images left out; lists are per scope, newest first.</summary>
    [Fact]
    public void Chats_round_trip_and_list_per_scope_newest_first()
    {
        var store = new ChatHistoryStore(_folder);
        var old = DateTimeOffset.Now.AddDays(-2);
        var chat = new SavedChat("a1", "Fix the build", ChatHistoryStore.CoderAgentScope)
        {
            Folder = @"D:\work",
            Created = old,
            Updated = old,
            ProviderId = "test",
            Model = "m",
            AgentSessionId = "s1",
            AgentId = "acme.agent",
            Entries =
            [
                new SavedChatEntry("user", "Fix it") { Attachments = [new SavedAttachment("file", "a.cs:3-9", @"D:\work\a.cs") { StartLine = 3, EndLine = 9 }] },
                new SavedChatEntry("assistant", "Done.") { Reasoning = "thinking" },
                new SavedChatEntry("tool", "ok") { Title = "Read a.cs", ToolName = "read_file", ToolArguments = "{}", Succeeded = true },
                new SavedChatEntry("notice", "Stopped."),
            ],
            Conversation = [ChatMessage.User("Fix it", [new ChatImage("image/png", [1, 2, 3])]), ChatMessage.Assistant("Done.", [new ToolCall("c1", "read_file", "{}")])],
        };
        store.Save(chat);
        store.Save(new SavedChat("b2", "Newer", ChatHistoryStore.CoderAgentScope) { Created = DateTimeOffset.Now, Updated = DateTimeOffset.Now });
        store.Save(new SavedChat("c3", "Elsewhere", "claude-code.view") { Updated = DateTimeOffset.Now });

        var fresh = new ChatHistoryStore(_folder); // from disk
        Assert.Equal(["Newer", "Fix the build"], fresh.List(ChatHistoryStore.CoderAgentScope).Select(c => c.Title));
        Assert.Equal(["Elsewhere"], fresh.List("claude-code.view").Select(c => c.Title));

        var loaded = fresh.Load("a1")!;
        Assert.Equal(("s1", "acme.agent", "test", "m", @"D:\work"), (loaded.AgentSessionId, loaded.AgentId, loaded.ProviderId, loaded.Model, loaded.Folder));
        Assert.Equal(["user", "assistant", "tool", "notice"], loaded.Entries.Select(e => e.Kind));
        Assert.Equal((3, 9), (loaded.Entries[0].Attachments![0].StartLine, loaded.Entries[0].Attachments![0].EndLine));
        Assert.Equal("thinking", loaded.Entries[1].Reasoning);
        Assert.True(loaded.Entries[2].Succeeded);
        Assert.Equal([ChatRole.User, ChatRole.Assistant], loaded.Conversation.Select(m => m.Role));
        Assert.Empty(loaded.Conversation[0].Images); // images aren't kept
        Assert.Equal("read_file", loaded.Conversation[1].ToolCalls.Single().Name);
    }

    /// <summary>Deleting removes a chat; clearing removes a scope's; a lost index is rebuilt from the chat files.</summary>
    [Fact]
    public void Delete_clear_and_a_rebuilt_index()
    {
        var store = new ChatHistoryStore(_folder);
        var changes = 0;
        store.Changed += (_, _) => changes++;
        store.Save(new SavedChat("a1", "One", "s") { Updated = DateTimeOffset.Now });
        store.Save(new SavedChat("b2", "Two", "s") { Updated = DateTimeOffset.Now });
        store.Save(new SavedChat("c3", "Three", "t") { Updated = DateTimeOffset.Now });

        store.Delete("a1");
        Assert.Equal(["Two"], store.List("s").Select(c => c.Title));
        Assert.Null(store.Load("a1"));

        File.Delete(Path.Combine(_folder, "index.json"));
        Assert.Equal(["Two"], new ChatHistoryStore(_folder).List("s").Select(c => c.Title));

        store.Clear("s");
        Assert.Empty(store.List("s"));
        Assert.Single(store.List("t"));
        Assert.Equal(5, changes);
        Assert.Null(store.Load("../evil")); // not a chat id
    }

    [Fact]
    public void Titles_come_from_the_first_line()
    {
        Assert.Equal("Fix the build please", ChatHistoryStore.TitleFrom("\n  Fix   the build please \nmore"));
        Assert.Equal("New Chat", ChatHistoryStore.TitleFrom("   "));
        Assert.Equal(58, ChatHistoryStore.TitleFrom(new string('x', 100)).Length);
    }
}
