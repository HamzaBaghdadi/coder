using System.Text;
using Coder.Core.Ai;
using Coder.Core.Git;
using Coder.Presentation.Mvvm;

namespace Coder.Presentation.Agent;

/// <summary>
/// Forking from a message, like rewinding a conversation: every message keeps a checkpoint of the folder's
/// files taken just before it was sent. From any of your messages you can put the code back to that
/// checkpoint, start a new chat from that point (the message ready to edit and send again, the original
/// chat kept in history), or both. A code restore snapshots the files first, so it can be undone.
/// </summary>
public sealed partial class AgentViewModel
{
    /// <summary>The earlier conversation, sent once with the first message of a forked agent chat (agents can't load half a session).</summary>
    private string? _forkContext;

    /// <summary>The title a forked chat gets when its first message is sent.</summary>
    private string? _forkTitle;

    /// <summary>A user message as shown, with its fork actions.</summary>
    private UserMessageItem NewUserMessage(string text, IReadOnlyList<AgentAttachment> attachments, int conversationIndex, string? checkpoint = null)
    {
        var item = new UserMessageItem(text, attachments) { ConversationIndex = conversationIndex, Checkpoint = checkpoint };
        item.ForkCodeCommand = new RelayCommand(() => _ = ForkCodeAsync(item));
        item.ForkConversationCommand = new RelayCommand(() => ForkConversation(item));
        item.ForkBothCommand = new RelayCommand(() => _ = ForkBothAsync(item));
        return item;
    }

    /// <summary>Snapshots the folder's files for a message about to be sent (quietly null when it can't).</summary>
    private async Task TakeCheckpointAsync(UserMessageItem item)
    {
        if (_services.Checkpoints is { } checkpoints && _workspace.Root() is { } root)
        {
            item.Checkpoint = await checkpoints.SnapshotAsync(root);
        }
    }

    /// <summary>"Fork code from here": after asking, the files go back to how they were before the message.</summary>
    public async Task<bool> ForkCodeAsync(UserMessageItem item)
    {
        if (IsBusy)
        {
            Notice = "Stop the agent before putting the code back.";
            return false;
        }

        if (item.Checkpoint is not { } checkpoint || _services.Checkpoints is not { } checkpoints || _workspace.Root() is not { } root)
        {
            Notice = "There is no snapshot of the code from before that message.";
            return false;
        }

        int changed;
        try
        {
            changed = await checkpoints.CountChangesSinceAsync(root, checkpoint);
        }
        catch (Exception exception) when (exception is GitException or IOException or UnauthorizedAccessException)
        {
            Notice = $"The code couldn't be compared with that snapshot: {exception.Message}";
            return false;
        }

        if (changed == 0)
        {
            AddNotice("The files are already as they were before that message.", isError: false);
            return true;
        }

        var files = changed == 1 ? "1 file" : $"{changed} files";
        if (_workspace.Confirm is { } confirm
            && !await confirm($"Put the code back to before this message?", $"{files} will go back to how they were when you sent it. You can undo this.", "Put Code Back"))
        {
            return false;
        }

        return await RestoreAsync(checkpoints, root, checkpoint, files);
    }

    private async Task<bool> RestoreAsync(WorkspaceCheckpoints checkpoints, string root, string checkpoint, string files)
    {
        string undo;
        try
        {
            undo = await checkpoints.RestoreAsync(root, checkpoint);
        }
        catch (Exception exception) when (exception is GitException or IOException or UnauthorizedAccessException)
        {
            AddNotice($"The code couldn't be put back: {exception.Message}", isError: true);
            return false;
        }

        Items.Add(new NoticeItem($"Code put back to before that message ({files}).", isError: false,
            new RelayCommand(() => _ = UndoRestoreAsync(checkpoints, root, undo)))
        {
            ActionLabel = "Undo",
        });
        SaveChat();
        return true;
    }

    private async Task UndoRestoreAsync(WorkspaceCheckpoints checkpoints, string root, string undo)
    {
        try
        {
            await checkpoints.RestoreAsync(root, undo);
            AddNotice("The code is back to how it was before the restore.", isError: false);
        }
        catch (Exception exception) when (exception is GitException or IOException or UnauthorizedAccessException)
        {
            AddNotice($"The restore couldn't be undone: {exception.Message}", isError: true);
        }
    }

    /// <summary>
    /// "Fork conversation from here": a new chat holding everything before the message, with the message in
    /// the input (its attachments too) to edit and send. The original chat stays in the history.
    /// </summary>
    public void ForkConversation(UserMessageItem item)
    {
        var index = Items.IndexOf(item);
        if (index < 0)
        {
            return;
        }

        Stop();
        SaveChat();
        var title = ChatTitle;
        var before = Items.Take(index).Select(Save).OfType<SavedChatEntry>().ToList();
        var conversation = _conversation.Where(m => m.Role != ChatRole.System).Take(item.ConversationIndex).ToList();

        _chatId = null; // a new chat: saved under its own id once its first message is sent
        _resumeSessionId = null;
        _resumeAgentId = null;
        OnPropertyChanged(nameof(ChatId));
        Items.Clear();
        _conversation.Clear();
        ResetAgentSession();
        foreach (var entry in before)
        {
            if (Restore(entry) is { } copy)
            {
                Items.Add(copy);
            }
        }

        _conversation.AddRange(conversation);
        _forkContext = before.Count > 0 ? Transcript(before) : null;
        _forkTitle = title.Length > 0 ? $"{title} (fork)" : null;
        ChatTitle = _forkTitle ?? string.Empty;
        Attachments.Clear();
        foreach (var attachment in item.Attachments)
        {
            Attachments.Add(attachment);
        }

        Input = item.Text;
        Notice = "Forked: edit the message and send it to go on from here. The original chat is in the history.";
        Usage = string.Empty;
        IsHistoryOpen = false;
        OnPropertyChanged(nameof(HasMessages));
        Focus();
        PrepareIfRunning();
    }

    /// <summary>"Fork code and conversation from here": the code goes back, then the conversation forks.</summary>
    public async Task<bool> ForkBothAsync(UserMessageItem item)
    {
        if (item.Checkpoint is not null && !await ForkCodeAsync(item))
        {
            return false;
        }

        ForkConversation(item);
        return true;
    }

    /// <summary>The first message of a forked agent chat carries the earlier conversation, since the agent starts a new session.</summary>
    private string WithForkContext(string text)
    {
        if (_forkContext is not { } context)
        {
            return text;
        }

        _forkContext = null;
        return $"{context}\n\nThe conversation goes on from here. My next message:\n\n{text}";
    }

    /// <summary>The earlier messages as plain text, for an agent that starts afresh (long replies are shortened).</summary>
    private static string Transcript(IReadOnlyList<SavedChatEntry> entries)
    {
        const int MaxEntry = 4000;
        const int MaxTotal = 60_000;
        // The most recent messages matter most: walk back from the end until the budget is spent.
        var kept = new List<string>();
        var total = 0;
        var cut = false;
        foreach (var entry in entries.Where(e => e.Kind is "user" or "assistant").Reverse())
        {
            var said = entry.Text.Length > MaxEntry ? entry.Text[..MaxEntry] + " […]" : entry.Text;
            var line = (entry.Kind == "user" ? "Me: " : "You: ") + said;
            if (total + line.Length > MaxTotal)
            {
                cut = true;
                break;
            }

            kept.Add(line);
            total += line.Length;
        }

        kept.Reverse();
        var text = new StringBuilder("This chat was forked from an earlier conversation. What was said before:\n");
        if (cut)
        {
            text.Append("\n[…earlier messages left out]\n");
        }

        foreach (var line in kept)
        {
            text.Append('\n').Append(line).Append('\n');
        }

        return text.ToString();
    }
}
