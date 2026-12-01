using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Coder.Core.Ai;
using Coder.Presentation.Mvvm;

namespace Coder.Presentation.Agent;

/// <summary>One row of the chat history page: a date group's header, or a saved chat.</summary>
public sealed class ChatHistoryRow
{
    private ChatHistoryRow(string label, string detail, string? id, bool isCurrent, ICommand? open, ICommand? delete)
    {
        Label = label;
        Detail = detail;
        Id = id;
        IsCurrent = isCurrent;
        OpenCommand = open;
        DeleteCommand = delete;
    }

    public string Label { get; }

    /// <summary>A chat's folder and time; empty for a header.</summary>
    public string Detail { get; }

    /// <summary>The chat's id; null for a header.</summary>
    public string? Id { get; }

    public bool IsHeader => Id is null;

    /// <summary>The chat shown now.</summary>
    public bool IsCurrent { get; }

    public ICommand? OpenCommand { get; }

    public ICommand? DeleteCommand { get; }

    public static ChatHistoryRow Header(string label) => new(label, string.Empty, null, false, null, null);

    public static ChatHistoryRow Chat(ChatSummary chat, string detail, bool isCurrent, ICommand open, ICommand delete) =>
        new(chat.Title, detail, chat.Id, isCurrent, open, delete);
}

/// <summary>Who a chat view talks to and where its history goes: Coder Agent, or one extension agent's own view.</summary>
/// <param name="Scope">Its history's scope (<see cref="ChatHistoryStore.CoderAgentScope"/>, or the view's id).</param>
/// <param name="Title">Shown in its header ("Semi Coder Agent", "Claude Code").</param>
public sealed record AgentChatOptions(string Scope, string Title)
{
    public static AgentChatOptions CoderAgent { get; } = new(ChatHistoryStore.CoderAgentScope, "Semi Coder Agent");

    /// <summary>The only agent this chat talks to (an extension's agent view); null for Coder Agent, which picks.</summary>
    public string? AgentId { get; init; }

    /// <summary>The agent's own icon (its extension's), shown when the chat is empty; null shows Coder's sparkle.</summary>
    public string? IconPath { get; init; }
}

/// <summary>
/// Chat history: each chat is saved as it goes (when a message is sent and when the turn ends), listed on the
/// history page by date, and opened again with its messages. A model chat continues where it was; a coding
/// agent's continues its session when the agent can load sessions, and starts a new one otherwise.
/// </summary>
public sealed partial class AgentViewModel
{
    private string? _chatId;
    private DateTimeOffset _chatCreated;
    private string _chatTitle = string.Empty;
    private bool _isHistoryOpen;
    private string _historyFilter = string.Empty;
    private string? _resumeSessionId;
    private string? _resumeAgentId;

    public ObservableCollection<ChatHistoryRow> HistoryRows { get; } = [];

    /// <summary>The chat shown now: its title (empty for a new chat).</summary>
    public string ChatTitle
    {
        get => _chatTitle;
        private set => SetProperty(ref _chatTitle, value);
    }

    /// <summary>The id of the chat shown now; null until its first message.</summary>
    public string? ChatId => _chatId;

    /// <summary>The history page shows instead of the chat.</summary>
    public bool IsHistoryOpen
    {
        get => _isHistoryOpen;
        set
        {
            if (SetProperty(ref _isHistoryOpen, value))
            {
                if (value)
                {
                    IsProvidersOpen = false;
                    HistoryFilter = string.Empty;
                    RefreshHistory();
                }
                else
                {
                    Focus();
                }
            }
        }
    }

    /// <summary>Text the history list is filtered by (in titles).</summary>
    public string HistoryFilter
    {
        get => _historyFilter;
        set
        {
            if (SetProperty(ref _historyFilter, value ?? string.Empty))
            {
                RefreshHistory();
            }
        }
    }

    public bool HasHistory => HistoryRows.Count > 0;

    public bool CanKeepHistory => _services.History is not null;

    public ICommand ToggleHistoryCommand => new RelayCommand(() => IsHistoryOpen = !IsHistoryOpen);

    public ICommand ClearHistoryCommand => new RelayCommand(() =>
    {
        _services.History?.Clear(Options.Scope);
        _chatId = null; // the chat shown stays, saved again as a new one if it goes on
    });

    /// <summary>Lists the scope's chats, filtered and grouped by date (Today, Yesterday, Previous 7 Days…).</summary>
    public void RefreshHistory()
    {
        HistoryRows.Clear();
        if (_services.History is not { } store)
        {
            OnPropertyChanged(nameof(HasHistory));
            return;
        }

        var filter = HistoryFilter.Trim();
        var now = DateTimeOffset.Now;
        string? group = null;
        foreach (var chat in store.List(Options.Scope).Where(c => filter.Length == 0 || c.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)))
        {
            var name = DateGroup(chat.Updated.ToLocalTime(), now);
            if (name != group)
            {
                HistoryRows.Add(ChatHistoryRow.Header(name));
                group = name;
            }

            var folder = chat.Folder is { Length: > 0 } path ? Path.GetFileName(path.TrimEnd('\\', '/')) : null;
            var when = WhenText(chat.Updated.ToLocalTime(), now);
            var id = chat.Id;
            HistoryRows.Add(ChatHistoryRow.Chat(chat, folder is null ? when : $"{folder} · {when}", id == _chatId,
                new RelayCommand(() => OpenChat(id)),
                new RelayCommand(() => DeleteChat(id))));
        }

        OnPropertyChanged(nameof(HasHistory));
    }

    /// <summary>Opens a saved chat in place of the one shown (which is saved first).</summary>
    public bool OpenChat(string id)
    {
        if (_services.History?.Load(id) is not { } chat)
        {
            Notice = "That chat couldn't be opened.";
            RefreshHistory();
            return false;
        }

        Stop();
        SaveChat();
        Items.Clear();
        _conversation.Clear();
        ResetAgentSession();
        Attachments.Clear();
        _forkContext = null;
        _forkTitle = null;
        Notice = null;
        Usage = string.Empty;

        _chatId = chat.Id;
        _chatCreated = chat.Created;
        ChatTitle = chat.Title;
        foreach (var entry in chat.Entries)
        {
            if (Restore(entry) is { } item)
            {
                Items.Add(item);
            }
        }

        _conversation.AddRange(chat.Conversation);
        _resumeSessionId = chat.AgentSessionId;
        _resumeAgentId = chat.AgentId;
        if (!IsLockedToAgent && chat.ProviderId is { Length: > 0 } provider && provider != _providerId
            && (provider.StartsWith(AgentProviderPrefix, StringComparison.Ordinal) ? _workspace.AgentServers.Any(a => a.ProviderId == provider) : Providers.Any(p => p.Id == provider)))
        {
            SelectModel(provider, chat.Model ?? string.Empty); // back to who the chat was with
        }

        OnPropertyChanged(nameof(HasMessages));
        OnPropertyChanged(nameof(ChatId));
        IsHistoryOpen = false;
        Focus();
        PrepareIfRunning();
        return true;
    }

    public void DeleteChat(string id)
    {
        _services.History?.Delete(id);
        if (id == _chatId)
        {
            _chatId = null;
            NewChat();
        }

        RefreshHistory();
    }

    /// <summary>Starts the chat's record with its first message, when it has none yet.</summary>
    private void BeginChat(string firstMessage, IReadOnlyList<AgentAttachment> attachments)
    {
        if (_chatId is not null)
        {
            return;
        }

        _chatId = ChatHistoryStore.NewId();
        _chatCreated = DateTimeOffset.Now;
        ChatTitle = _forkTitle ?? ChatHistoryStore.TitleFrom(firstMessage.Length > 0 ? firstMessage : string.Join(", ", attachments.Select(a => a.Name)));
        _forkTitle = null;
        OnPropertyChanged(nameof(ChatId));
    }

    /// <summary>Saves the chat shown (when it has a message) to the history.</summary>
    public void SaveChat()
    {
        if (_services.History is not { } store || _chatId is null || !Items.OfType<UserMessageItem>().Any())
        {
            return;
        }

        var chat = new SavedChat(_chatId, ChatTitle.Length > 0 ? ChatTitle : "New Chat", Options.Scope)
        {
            Folder = _workspace.Root(),
            Created = _chatCreated,
            Updated = DateTimeOffset.Now,
            ProviderId = _providerId,
            Model = _model,
            AgentSessionId = _agentSessionId ?? _resumeSessionId,
            AgentId = _agentSessionFor ?? _resumeAgentId,
            Entries = [.. Items.Select(Save).OfType<SavedChatEntry>()],
            Conversation = [.. _conversation.Where(m => m.Role != ChatRole.System)],
        };
        try
        {
            store.Save(chat);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Notice = $"The chat couldn't be saved: {exception.Message}";
        }
    }

    private static SavedChatEntry? Save(ChatItem item) => item switch
    {
        UserMessageItem user => new SavedChatEntry("user", user.Text)
        {
            Attachments = user.Attachments.Count == 0 ? null
                : [.. user.Attachments.Select(a => new SavedAttachment(a.Kind.ToString().ToLowerInvariant(), a.Name, a.Path) { StartLine = a.StartLine, EndLine = a.EndLine })],
            Checkpoint = user.Checkpoint,
            ConversationIndex = user.ConversationIndex,
        },
        AssistantMessageItem assistant when assistant.Text.Length > 0 || assistant.HasReasoning =>
            new SavedChatEntry("assistant", assistant.Text) { Reasoning = assistant.HasReasoning ? assistant.Reasoning : null },
        ToolCallItem tool => new SavedChatEntry("tool", tool.Result)
        {
            Title = tool.Title,
            ToolName = tool.Call.Name,
            ToolArguments = tool.Call.Arguments,
            Succeeded = tool.Status == ToolStatus.Succeeded,
        },
        NoticeItem notice => new SavedChatEntry("notice", notice.Text) { IsError = notice.IsError },
        _ => null,
    };

    private ChatItem? Restore(SavedChatEntry entry)
    {
        switch (entry.Kind)
        {
            case "user":
                var attachments = (entry.Attachments ?? []).Select(a => new AgentAttachment(
                    Enum.TryParse<AttachmentKind>(a.Kind, ignoreCase: true, out var kind) ? kind : AttachmentKind.File, a.Name)
                {
                    Path = a.Path,
                    StartLine = a.StartLine,
                    EndLine = a.EndLine,
                }).ToList();
                return NewUserMessage(entry.Text, attachments, entry.ConversationIndex ?? 0, entry.Checkpoint);
            case "assistant":
                var message = new AssistantMessageItem { Author = Author };
                if (entry.Reasoning is { Length: > 0 } reasoning)
                {
                    message.AppendReasoning(reasoning);
                }

                message.AppendText(entry.Text);
                message.Complete();
                return message;
            case "tool":
                return new ToolCallItem(new ToolCall(ChatHistoryStore.NewId(), entry.ToolName ?? "tool", entry.ToolArguments ?? "{}"), entry.Title ?? entry.ToolName ?? "Tool")
                {
                    Result = entry.Text,
                    Status = entry.Succeeded ? ToolStatus.Succeeded : ToolStatus.Failed,
                };
            case "notice":
                return new NoticeItem(entry.Text, entry.IsError);
            default:
                return null;
        }
    }

    private static string DateGroup(DateTimeOffset when, DateTimeOffset now)
    {
        var days = (now.Date - when.Date).Days;
        return days switch
        {
            <= 0 => "Today",
            1 => "Yesterday",
            < 7 => "Previous 7 Days",
            < 30 => "Previous 30 Days",
            _ => when.Year == now.Year ? when.ToString("MMMM", CultureInfo.CurrentCulture) : when.ToString("MMMM yyyy", CultureInfo.CurrentCulture),
        };
    }

    private static string WhenText(DateTimeOffset when, DateTimeOffset now)
    {
        var ago = now - when;
        return ago.TotalMinutes < 1 ? "just now"
            : ago.TotalHours < 1 ? $"{(int)ago.TotalMinutes} min ago"
            : when.Date == now.Date ? when.ToString("t", CultureInfo.CurrentCulture)
            : (now.Date - when.Date).Days < 7 ? when.ToString("ddd t", CultureInfo.CurrentCulture)
            : when.ToString("d", CultureInfo.CurrentCulture);
    }
}
