using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Coder.Core.Acp;
using Coder.Presentation.Mvvm;
using Coder.Presentation.Palette;

namespace Coder.Presentation.Agent;

/// <summary>A <c>/command</c> the chat offers as you type: the agent's commands and skills, and Coder's own.</summary>
/// <param name="Source">Who runs it: the agent's name, or "Coder" for those the chat handles itself.</param>
public sealed record SlashCommand(string Name, string? Description, string? Hint, string Source)
{
    public string Label => "/" + Name;
}

/// <summary>
/// What a coding agent's session offers beyond messages: its modes (how freely it may act: ask before edits,
/// edit on its own, plan only…) and models, each with a picker; its commands, completed in the input as you type
/// <c>/</c>; and how full its context is (the ring beside Send). Model chats show their context the same way.
/// </summary>
public sealed partial class AgentViewModel
{
    /// <summary>Commands the chat runs itself, in every chat.</summary>
    private static readonly SlashCommand[] OwnCommands =
    [
        new("clear", "Start a new chat (this one stays in the history)", null, "Semi Coder"),
        new("history", "Show the chat history", null, "Semi Coder"),
    ];

    private int _sessionGeneration;
    private Task<AcpSessionInfo>? _sessionOpening;
    private IReadOnlyList<AcpChoice> _agentModes = [];
    private IReadOnlyList<AcpChoice> _agentModels = [];
    private string? _agentModeId;
    private string? _agentModelId;
    private string? _preferredModeId;
    private string? _preferredModelId;
    private IReadOnlyList<AcpCommand> _agentCommands = [];
    private string? _agentCommandsFor;
    private long _contextUsed;
    private long _contextSize;
    private decimal? _cost;
    private int _slashIndex;

    /// <summary>The <c>/commands</c> matching what is typed (the input starts with <c>/</c> and has no space yet).</summary>
    public ObservableCollection<SlashCommand> SlashSuggestions { get; } = [];

    public bool HasSlashSuggestions => SlashSuggestions.Count > 0;

    /// <summary>The highlighted suggestion (Up and Down move it; Tab or Enter take it).</summary>
    public int SlashIndex
    {
        get => _slashIndex;
        set => SetProperty(ref _slashIndex, SlashSuggestions.Count == 0 ? 0 : (value % SlashSuggestions.Count + SlashSuggestions.Count) % SlashSuggestions.Count);
    }

    /// <summary>The agent offers modes: the mode button shows.</summary>
    public bool HasAgentModes => SelectedAgent is not null && _agentModes.Count > 0;

    public string ModeLabel => _agentModes.FirstOrDefault(m => m.Id == _agentModeId)?.Name ?? string.Empty;

    /// <summary>The agent offers models: the model button picks among them (an agent's own chat).</summary>
    public bool HasAgentModels => SelectedAgent is not null && _agentModels.Count > 0;

    public string? AgentModelName => _agentModels.FirstOrDefault(m => m.Id == _agentModelId)?.Name;

    public ICommand PickModeCommand => new RelayCommand(() => PickAgentMode());

    /// <summary>How much of the model's context the conversation fills, 0 to 1; 0 when unknown.</summary>
    public double ContextFraction => _contextSize > 0 ? Math.Clamp((double)_contextUsed / _contextSize, 0, 1) : 0;

    public bool HasContextUsage => _contextSize > 0 && _contextUsed > 0;

    /// <summary>The ring's tooltip: tokens used of the window, and the cost when the agent says.</summary>
    public string ContextText
    {
        get
        {
            if (!HasContextUsage)
            {
                return string.Empty;
            }

            var text = $"Context: {Tokens(_contextUsed)} of {Tokens(_contextSize)} tokens ({ContextFraction:P0})";
            if (_cost is { } cost)
            {
                text += $"\nCost of this chat: ${cost.ToString("0.00", CultureInfo.InvariantCulture)}";
            }

            return ContextFraction >= 0.8 ? text + "\nNearly full: start a new chat, or send /compact" : text;
        }
    }

    private static string Tokens(long count) => count >= 1_000_000 ? $"{count / 1_000_000.0:0.#}M" : count >= 1000 ? $"{count / 1000.0:0.#}K" : count.ToString(CultureInfo.InvariantCulture);

    /// <summary>Records how full the context is (an agent's usage, or a model's tokens against its window).</summary>
    private void SetContextUsage(long used, long size, decimal? cost)
    {
        _contextUsed = used;
        _contextSize = size;
        _cost = cost ?? _cost;
        OnPropertyChanged(nameof(ContextFraction));
        OnPropertyChanged(nameof(HasContextUsage));
        OnPropertyChanged(nameof(ContextText));
    }

    private void ClearContextUsage()
    {
        _cost = null;
        SetContextUsage(0, 0, null);
    }

    /// <summary>A new session's modes and models; the user's earlier choices (kept across chats) are applied to it.</summary>
    private async Task ApplySessionInfoAsync(AcpClient client, AcpSessionInfo info)
    {
        _agentModes = info.Modes;
        _agentModels = info.Models;
        _agentModeId = info.CurrentModeId;
        _agentModelId = info.CurrentModelId;
        RaiseSessionChoices();
        try
        {
            if (_preferredModeId is { } mode && mode != _agentModeId && _agentModes.Any(m => m.Id == mode))
            {
                await client.SetModeAsync(info.Id, mode, CancellationToken.None);
                _agentModeId = mode;
            }

            if (_preferredModelId is { } model && model != _agentModelId && _agentModels.Any(m => m.Id == model))
            {
                await client.SetModelAsync(info.Id, model, CancellationToken.None);
                _agentModelId = model;
            }
        }
        catch (AcpException exception)
        {
            Notice = exception.Message;
        }

        RaiseSessionChoices();
    }

    private void RaiseSessionChoices()
    {
        OnPropertyChanged(nameof(HasAgentModes));
        OnPropertyChanged(nameof(ModeLabel));
        OnPropertyChanged(nameof(HasAgentModels));
        OnPropertyChanged(nameof(AgentModelName));
        OnPropertyChanged(nameof(ModelLabel));
    }

    /// <summary>The session's modes in the palette; picking one switches now and for the next chats.</summary>
    public void PickAgentMode()
    {
        if (!HasAgentModes)
        {
            return;
        }

        var rows = _agentModes.Select(mode => new PaletteItem(mode.Name, mode.Description ?? string.Empty, mode.Id == _agentModeId ? "current" : null, () => SetAgentChoiceAsync(mode: mode.Id))).ToList();
        _workspace.Palette.Pick(new PickProvider($"Mode for {SelectedAgent!.Name}", query => CommandPaletteViewModel.Rank(rows, query)));
    }

    /// <summary>The session's models in the palette; picking one switches now and for the next chats.</summary>
    private void PickAgentModel()
    {
        var rows = _agentModels.Select(model => new PaletteItem(model.Name, model.Description ?? string.Empty, model.Id == _agentModelId ? "current" : null, () => SetAgentChoiceAsync(model: model.Id))).ToList();
        _workspace.Palette.Pick(new PickProvider($"Model for {SelectedAgent!.Name}", query => CommandPaletteViewModel.Rank(rows, query)));
    }

    private async Task SetAgentChoiceAsync(string? mode = null, string? model = null)
    {
        _preferredModeId = mode ?? _preferredModeId;
        _preferredModelId = model ?? _preferredModelId;
        if (_agentSessionId is not { } session || SelectedAgent is not { } agent || !_agentConnections.TryGetValue(agent.Id, out var connection) || connection.Client is not { } client)
        {
            return;
        }

        try
        {
            if (mode is not null)
            {
                await client.SetModeAsync(session, mode, CancellationToken.None);
                _agentModeId = mode;
            }

            if (model is not null)
            {
                await client.SetModelAsync(session, model, CancellationToken.None);
                _agentModelId = model;
            }
        }
        catch (AcpException exception)
        {
            Notice = $"{agent.Name}: {exception.Message}";
        }

        RaiseSessionChoices();
        Focus();
    }

    /// <summary>Updates about the session itself (not the turn): its commands, a mode it switched to, its usage.</summary>
    private bool HandleSessionUpdate(string sessionId, AcpUpdate update)
    {
        switch (update)
        {
            case AcpCommandsUpdate commands:
                _agentCommands = commands.Commands; // the agent's, whichever session said it
                _agentCommandsFor = _agentSessionFor ?? SelectedAgent?.Id;
                UpdateSlashSuggestions();
                return true;
            case AcpModeUpdate mode when sessionId == _agentSessionId:
                _agentModeId = mode.ModeId;
                RaiseSessionChoices();
                return true;
            case AcpUsageUpdate usage when sessionId == _agentSessionId:
                SetContextUsage(usage.Used, usage.Size, usage.Cost);
                return true;
            default:
                return false;
        }
    }

    /// <summary>The commands this chat offers now: its own, then the picked agent's.</summary>
    private IEnumerable<SlashCommand> AvailableCommands()
    {
        foreach (var own in OwnCommands)
        {
            yield return own;
        }

        if (SelectedAgent is { } agent && _agentCommandsFor == agent.Id)
        {
            foreach (var command in _agentCommands.Where(c => OwnCommands.All(o => o.Name != c.Name)))
            {
                yield return new SlashCommand(command.Name, command.Description, command.Hint, agent.Name);
            }
        }
    }

    /// <summary>Fills <see cref="SlashSuggestions"/> from the input: names starting with what's typed first, then names containing it.</summary>
    private void UpdateSlashSuggestions()
    {
        var input = Input;
        var typing = input.StartsWith('/') && !input.Contains(' ', StringComparison.Ordinal) && !input.Contains('\n', StringComparison.Ordinal);
        var query = typing ? input[1..] : string.Empty;
        var matches = !typing ? []
            : query.Length == 0 ? AvailableCommands().Take(50).ToList() // all, the chat's own first
            : AvailableCommands()
                .Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(c => c.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(c => c.Name.Length)
                .Take(50)
                .ToList();
        if (matches.Count == 1 && matches[0].Name.Equals(query, StringComparison.OrdinalIgnoreCase) && matches[0].Hint is null)
        {
            matches.Clear(); // typed in full: nothing left to suggest
        }

        if (!matches.SequenceEqual(SlashSuggestions))
        {
            SlashSuggestions.Clear();
            foreach (var match in matches)
            {
                SlashSuggestions.Add(match);
            }

            SlashIndex = 0;
            OnPropertyChanged(nameof(HasSlashSuggestions));
        }
    }

    /// <summary>Takes the highlighted suggestion: the input becomes <c>/name </c>, ready for what follows.</summary>
    public void AcceptSlashSuggestion()
    {
        if (SlashSuggestions.Count == 0)
        {
            return;
        }

        var command = SlashSuggestions[Math.Clamp(SlashIndex, 0, SlashSuggestions.Count - 1)];
        Input = command.Label + " ";
        SlashSuggestions.Clear();
        OnPropertyChanged(nameof(HasSlashSuggestions));
    }

    public void DismissSlashSuggestions()
    {
        SlashSuggestions.Clear();
        OnPropertyChanged(nameof(HasSlashSuggestions));
    }

    /// <summary>A message that is one of the chat's own commands runs here instead of being sent; true when it was.</summary>
    private bool RunOwnCommand(string text)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "/clear":
                Input = string.Empty;
                NewChat();
                return true;
            case "/history":
                Input = string.Empty;
                IsHistoryOpen = true;
                return true;
            default:
                return false;
        }
    }
}
