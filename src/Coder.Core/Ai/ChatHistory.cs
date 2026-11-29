using System.Text.Json;
using System.Text.Json.Serialization;

namespace Coder.Core.Ai;

/// <summary>A saved chat in the history list: enough to show and sort it without reading the whole chat.</summary>
/// <param name="Scope">Which chat it belongs to: Coder Agent (<see cref="ChatHistoryStore.CoderAgentScope"/>) or an extension's agent view (its id).</param>
/// <param name="Folder">The folder open when the chat started, or null.</param>
public sealed record ChatSummary(string Id, string Title, string Scope, string? Folder, DateTimeOffset Created, DateTimeOffset Updated);

/// <summary>An attachment as the history keeps it: its name and path (image bytes are not kept).</summary>
public sealed record SavedAttachment(string Kind, string Name, string? Path)
{
    public int? StartLine { get; init; }

    public int? EndLine { get; init; }
}

/// <summary>One entry of a saved chat as shown: a message, a tool card or a notice.</summary>
/// <param name="Kind"><c>user</c>, <c>assistant</c>, <c>tool</c> or <c>notice</c>.</param>
public sealed record SavedChatEntry(string Kind, string Text)
{
    /// <summary>An assistant message's reasoning.</summary>
    public string? Reasoning { get; init; }

    /// <summary>A tool card's title.</summary>
    public string? Title { get; init; }

    /// <summary>A tool's name and arguments.</summary>
    public string? ToolName { get; init; }

    public string? ToolArguments { get; init; }

    /// <summary>A tool card's outcome: true when it succeeded.</summary>
    public bool Succeeded { get; init; }

    /// <summary>A notice that was an error.</summary>
    public bool IsError { get; init; }

    public IReadOnlyList<SavedAttachment>? Attachments { get; init; }

    /// <summary>A user message's code checkpoint: the folder's files just before it was sent.</summary>
    public string? Checkpoint { get; init; }

    /// <summary>A user message's place in the conversation the model saw (how many messages came before it).</summary>
    public int? ConversationIndex { get; init; }
}

/// <summary>A whole saved chat: what it showed, the conversation the model saw, and who it talked to.</summary>
public sealed record SavedChat(string Id, string Title, string Scope)
{
    public string? Folder { get; init; }

    public DateTimeOffset Created { get; init; }

    public DateTimeOffset Updated { get; init; }

    /// <summary>The provider (or <c>agent:…</c>) and model picked when it was saved.</summary>
    public string? ProviderId { get; init; }

    public string? Model { get; init; }

    /// <summary>A coding agent's session id, to continue the conversation when the agent can load sessions.</summary>
    public string? AgentSessionId { get; init; }

    /// <summary>The agent the session belongs to.</summary>
    public string? AgentId { get; init; }

    public IReadOnlyList<SavedChatEntry> Entries { get; init; } = [];

    /// <summary>The conversation sent to a model (images left out); empty for agent chats.</summary>
    public IReadOnlyList<ChatMessage> Conversation { get; init; } = [];

    [JsonIgnore]
    public ChatSummary Summary => new(Id, Title, Scope, Folder, Created, Updated);
}

/// <summary>
/// Chat history on disk: one JSON file per chat in a folder, and an index of their summaries so the list
/// opens without reading every chat. Writes replace files whole (a temporary file moved over the old one).
/// Images are not kept: they are left out of the conversation, and attachments keep only their name.
/// </summary>
public sealed class ChatHistoryStore
{
    /// <summary>The scope of Coder Agent's own chats.</summary>
    public const string CoderAgentScope = "coder-agent";

    /// <summary>At most this many chats are kept per scope; the oldest go first.</summary>
    public const int MaxChatsPerScope = 200;

    private const string IndexFile = "index.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly object _gate = new();
    private List<ChatSummary>? _index;

    public ChatHistoryStore(string folder) => Folder = folder;

    public string Folder { get; }

    /// <summary>Raised after a chat is saved or deleted.</summary>
    public event EventHandler? Changed;

    /// <summary>The chats of one scope, newest first.</summary>
    public IReadOnlyList<ChatSummary> List(string scope)
    {
        lock (_gate)
        {
            return [.. Index().Where(c => c.Scope == scope).OrderByDescending(c => c.Updated)];
        }
    }

    /// <summary>A chat, or null when it is gone or unreadable.</summary>
    public SavedChat? Load(string id)
    {
        if (!IsValidId(id))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SavedChat>(File.ReadAllText(ChatPath(id)), Json);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Saves a chat (replacing it), then drops the scope's oldest chats beyond <see cref="MaxChatsPerScope"/>.</summary>
    public void Save(SavedChat chat)
    {
        if (!IsValidId(chat.Id))
        {
            throw new ArgumentException($"Not a chat id: {chat.Id}", nameof(chat));
        }

        var kept = chat with { Conversation = [.. chat.Conversation.Select(m => m.Images.Count == 0 ? m : m with { Images = [] })] };
        lock (_gate)
        {
            Directory.CreateDirectory(Folder);
            WriteAtomic(ChatPath(chat.Id), JsonSerializer.Serialize(kept, Json));
            var index = Index();
            index.RemoveAll(c => c.Id == chat.Id);
            index.Add(kept.Summary);
            foreach (var old in index.Where(c => c.Scope == chat.Scope).OrderByDescending(c => c.Updated).Skip(MaxChatsPerScope).ToList())
            {
                index.Remove(old);
                TryDelete(ChatPath(old.Id));
            }

            WriteIndex(index);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Delete(string id)
    {
        lock (_gate)
        {
            var index = Index();
            if (index.RemoveAll(c => c.Id == id) == 0)
            {
                return;
            }

            TryDelete(ChatPath(id));
            WriteIndex(index);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Deletes every chat of a scope.</summary>
    public void Clear(string scope)
    {
        lock (_gate)
        {
            var index = Index();
            foreach (var chat in index.Where(c => c.Scope == scope).ToList())
            {
                index.Remove(chat);
                TryDelete(ChatPath(chat.Id));
            }

            WriteIndex(index);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A new chat id.</summary>
    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>A chat's title from its first message: the first line, cut to a readable length.</summary>
    public static string TitleFrom(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;
        line = string.Join(' ', line.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return line.Length == 0 ? "New Chat" : line.Length <= 60 ? line : line[..57].TrimEnd() + "…";
    }

    private static bool IsValidId(string id) => id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private string ChatPath(string id) => Path.Combine(Folder, id + ".json");

    private List<ChatSummary> Index()
    {
        if (_index is not null)
        {
            return _index;
        }

        try
        {
            _index = JsonSerializer.Deserialize<List<ChatSummary>>(File.ReadAllText(Path.Combine(Folder, IndexFile)), Json) ?? [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _index = Rebuild(); // missing or damaged: read the chats themselves
        }

        return _index;
    }

    private List<ChatSummary> Rebuild()
    {
        if (!Directory.Exists(Folder))
        {
            return [];
        }

        var found = new List<ChatSummary>();
        foreach (var file in Directory.EnumerateFiles(Folder, "*.json").Where(f => !string.Equals(Path.GetFileName(f), IndexFile, StringComparison.OrdinalIgnoreCase)))
        {
            if (Load(Path.GetFileNameWithoutExtension(file)) is { } chat)
            {
                found.Add(chat.Summary);
            }
        }

        return found;
    }

    private void WriteIndex(List<ChatSummary> index)
    {
        try
        {
            WriteAtomic(Path.Combine(Folder, IndexFile), JsonSerializer.Serialize(index, Json));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // the index is rebuilt from the chats next time
        }
    }

    private static void WriteAtomic(string path, string text)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, text);
        File.Move(temporary, path, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // gone already, or in use: it is out of the index either way
        }
    }
}
