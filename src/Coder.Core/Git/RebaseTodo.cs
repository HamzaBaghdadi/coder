namespace Coder.Core.Git;

/// <summary>What an interactive rebase does with one commit.</summary>
public enum RebaseAction
{
    Pick,
    Reword,
    Edit,
    Squash,
    Fixup,
    Drop,
}

/// <summary>
/// One line of a rebase plan. Commit lines (<see cref="Action"/> set) can be changed and moved; other
/// lines (<c>exec</c>, <c>break</c>, <c>label</c>, <c>update-ref</c>…) are kept exactly as written.
/// </summary>
/// <param name="MarkedMessage">Newer git writes the subject as a comment: <c>pick 1a2b3c4 # Subject</c>; kept that way.</param>
public sealed record RebaseTodoEntry(RebaseAction? Action, string Hash, string Message, string Line, bool MarkedMessage = false)
{
    public bool IsCommit => Action is not null;

    /// <summary>The line as git reads it: the action's full name, the commit and its subject.</summary>
    public string Format() => Action is { } action
        ? $"{RebaseTodo.Name(action)} {Hash}{(Message.Length > 0 ? (MarkedMessage ? " # " : " ") + Message : string.Empty)}"
        : Line;
}

/// <summary>
/// git's interactive rebase plan (<c>.git/rebase-merge/git-rebase-todo</c>): the commands, one per line,
/// then git's help in comments. An empty plan aborts the rebase.
/// </summary>
public sealed record RebaseTodo(IReadOnlyList<RebaseTodoEntry> Entries, string Comments)
{
    /// <summary>The file git hands its editor for an interactive rebase.</summary>
    public const string FileName = "git-rebase-todo";

    /// <summary>True for the plan's file (git also names a backup <c>git-rebase-todo.backup</c>, which isn't).</summary>
    public static bool IsTodoFile(string path) =>
        string.Equals(Path.GetFileName(path), FileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>git's summary line, e.g. "Rebase 1a2b3c4..5d6e7f8 onto 1a2b3c4 (3 commands)", or null.</summary>
    public string? Summary => Comments.Split('\n')
        .Select(line => line.TrimStart('#', ' ').TrimEnd('\r'))
        .FirstOrDefault(line => line.StartsWith("Rebase ", StringComparison.Ordinal));

    public static RebaseTodo Parse(string text)
    {
        var entries = new List<RebaseTodoEntry>();
        var comments = new List<string>();
        foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0 || line.TrimStart().StartsWith('#'))
            {
                if (entries.Count > 0 || comments.Count > 0 || line.Length > 0)
                {
                    comments.Add(line);
                }

                continue;
            }

            entries.Add(ParseLine(line.Trim()));
        }

        // Comment lines before the first command are rare (git writes them last); they stay with the rest.
        return new RebaseTodo(entries, string.Join('\n', comments).Trim('\n'));
    }

    /// <summary>The plan as git reads it, with git's comments kept below the commands.</summary>
    public string Format()
    {
        var lines = Entries.Select(entry => entry.Format()).ToList();
        if (Comments.Length > 0)
        {
            lines.Add(string.Empty);
            lines.Add(Comments);
        }

        return string.Join('\n', lines) + "\n";
    }

    public static string Name(RebaseAction action) => action switch
    {
        RebaseAction.Pick => "pick",
        RebaseAction.Reword => "reword",
        RebaseAction.Edit => "edit",
        RebaseAction.Squash => "squash",
        RebaseAction.Fixup => "fixup",
        RebaseAction.Drop => "drop",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    private static RebaseTodoEntry ParseLine(string line)
    {
        var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        RebaseAction? action = parts[0].ToLowerInvariant() switch
        {
            "p" or "pick" => RebaseAction.Pick,
            "r" or "reword" => RebaseAction.Reword,
            "e" or "edit" => RebaseAction.Edit,
            "s" or "squash" => RebaseAction.Squash,
            "f" or "fixup" => RebaseAction.Fixup,
            "d" or "drop" => RebaseAction.Drop,
            _ => null,
        };

        // "fixup -C <commit>" keeps an option the simple form can't show: the line stays as written.
        if (action is null || parts.Length < 2 || parts[1].StartsWith('-'))
        {
            return new RebaseTodoEntry(null, string.Empty, string.Empty, line);
        }

        var message = parts.Length > 2 ? parts[2] : string.Empty;
        var marked = message.StartsWith("# ", StringComparison.Ordinal);
        return new RebaseTodoEntry(action, parts[1], marked ? message[2..] : message, line, marked);
    }
}
