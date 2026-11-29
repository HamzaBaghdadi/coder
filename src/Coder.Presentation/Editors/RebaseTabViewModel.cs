using System.Collections.ObjectModel;
using Coder.Core.Git;
using Coder.Presentation.Mvvm;

namespace Coder.Presentation.Editors;

/// <summary>One commit in the interactive rebase view, or a line kept as written (<c>exec</c>, <c>break</c>…).</summary>
public sealed class RebaseRowViewModel(RebaseTodoEntry entry) : ObservableObject
{
    private RebaseAction? _action = entry.Action;

    public RebaseTodoEntry Entry { get; } = entry;

    public bool IsCommit => Entry.IsCommit;

    public string ShortHash => Entry.Hash.Length > 7 ? Entry.Hash[..7] : Entry.Hash;

    /// <summary>The commit's subject, or the whole line for lines kept as written.</summary>
    public string Text => IsCommit ? Entry.Message : Entry.Line;

    public RebaseAction? Action
    {
        get => _action;
        set
        {
            if (IsCommit && value is not null && SetProperty(ref _action, value))
            {
                OnPropertyChanged(nameof(IsDropped));
            }
        }
    }

    public bool IsDropped => _action == RebaseAction.Drop;

    public RebaseTodoEntry ToEntry() => Entry with { Action = _action };
}

/// <summary>
/// git's interactive rebase plan as a list, like GitLens: choose what happens to each commit, reorder
/// them, then Start (the plan is saved and git goes on) or Abort (an empty plan: git stops and nothing
/// changes). git waits until the tab closes; closing it any other way aborts, so nothing runs by accident.
/// </summary>
public sealed class RebaseTabViewModel : TabViewModel
{
    private readonly string _comments;
    private string? _filePath;
    private bool _finished;

    public RebaseTabViewModel(string path, string text)
    {
        _filePath = path;
        var todo = RebaseTodo.Parse(text);
        _comments = todo.Comments;
        Summary = todo.Summary ?? "Interactive Rebase";
        foreach (var entry in todo.Entries)
        {
            var row = new RebaseRowViewModel(entry);
            row.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Problem));
            Rows.Add(row);
        }

        Rows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(Problem));
    }

    public static IReadOnlyList<RebaseAction> Actions { get; } = Enum.GetValues<RebaseAction>();

    public override string Title => "Interactive Rebase";

    public override string Description => _filePath ?? string.Empty;

    public override string? FilePath
    {
        get => _filePath;
        set => SetProperty(ref _filePath, value);
    }

    /// <summary>git's own line, e.g. "Rebase 1a2b3c4..5d6e7f8 onto 1a2b3c4 (3 commands)".</summary>
    public string Summary { get; }

    /// <summary>In the order git applies them: the oldest commit first.</summary>
    public ObservableCollection<RebaseRowViewModel> Rows { get; } = [];

    /// <summary>Raised once the plan was written (started or aborted): the tab should close.</summary>
    public event EventHandler? Finished;

    /// <summary>Moves a row up (<paramref name="step"/> -1) or down (+1).</summary>
    public void Move(RebaseRowViewModel row, int step)
    {
        var index = Rows.IndexOf(row);
        var target = index + step;
        if (index >= 0 && target >= 0 && target < Rows.Count)
        {
            Rows.Move(index, target);
        }
    }

    /// <summary>
    /// A squash or fixup melds into the commit above it, so the first commit can't be one (git would
    /// refuse the whole plan).
    /// </summary>
    public string? Problem =>
        Rows.FirstOrDefault(row => row is { IsCommit: true, IsDropped: false }) is { Action: RebaseAction.Squash or RebaseAction.Fixup }
            ? "The first commit can't be squashed or fixed up: there is no commit before it to meld into."
            : null;

    /// <summary>The plan as git will read it.</summary>
    public string Format() => new RebaseTodo([.. Rows.Select(row => row.ToEntry())], _comments).Format();

    public async Task StartAsync()
    {
        if (_filePath is { } path && !_finished)
        {
            await File.WriteAllTextAsync(path, Format());
            Finish();
        }
    }

    public async Task AbortAsync()
    {
        if (_filePath is { } path && !_finished)
        {
            await File.WriteAllTextAsync(path, string.Empty); // git: "Nothing to do", and the branch is left as it was
            Finish();
        }
    }

    /// <summary>Closing the tab without Start aborts: the rebase only runs when asked to.</summary>
    public override void Close()
    {
        if (!_finished && _filePath is { } path)
        {
            try
            {
                File.WriteAllText(path, string.Empty);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // git has already stopped waiting for it
            }

            _finished = true;
        }
    }

    private void Finish()
    {
        _finished = true;
        Finished?.Invoke(this, EventArgs.Empty);
    }
}
