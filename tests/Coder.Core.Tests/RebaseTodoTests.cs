using Coder.Core.Git;

namespace Coder.Core.Tests;

public sealed class RebaseTodoTests
{
    private const string GitTodo = """
        pick 1a2b3c4 First commit
        p 5d6e7f8 Second: with a colon
        fixup -C 9a8b7c6 Keeps its option
        exec dotnet test
        squash 0f0e0d0 Third

        # Rebase 1111111..0f0e0d0 onto 1111111 (5 commands)
        #
        # Commands:
        # p, pick <commit> = use commit
        """;

    [Fact]
    public void Reads_commits_short_forms_and_lines_it_must_keep()
    {
        var todo = RebaseTodo.Parse(GitTodo.Replace("\n", "\r\n", StringComparison.Ordinal));

        Assert.Equal(5, todo.Entries.Count);
        Assert.Equal(new RebaseTodoEntry(RebaseAction.Pick, "1a2b3c4", "First commit", "pick 1a2b3c4 First commit"), todo.Entries[0]);
        Assert.Equal(RebaseAction.Pick, todo.Entries[1].Action);
        Assert.Equal("Second: with a colon", todo.Entries[1].Message);
        Assert.False(todo.Entries[2].IsCommit); // an option the list can't show: kept as written
        Assert.Equal("fixup -C 9a8b7c6 Keeps its option", todo.Entries[2].Line);
        Assert.False(todo.Entries[3].IsCommit);
        Assert.Equal(RebaseAction.Squash, todo.Entries[4].Action);
        Assert.Equal("Rebase 1111111..0f0e0d0 onto 1111111 (5 commands)", todo.Summary);
    }

    [Fact]
    public void Writes_full_action_names_in_the_new_order_and_keeps_gits_help()
    {
        var todo = RebaseTodo.Parse(GitTodo);
        var entries = todo.Entries.ToList();
        (entries[0], entries[4]) = (entries[4] with { Action = RebaseAction.Reword }, entries[0] with { Action = RebaseAction.Drop });

        var text = (todo with { Entries = entries }).Format();

        Assert.StartsWith(
            "reword 0f0e0d0 Third\npick 5d6e7f8 Second: with a colon\nfixup -C 9a8b7c6 Keeps its option\nexec dotnet test\ndrop 1a2b3c4 First commit\n\n# Rebase",
            text,
            StringComparison.Ordinal);
        Assert.EndsWith("# p, pick <commit> = use commit\n", text, StringComparison.Ordinal);
        Assert.Equal(todo.Entries.Count, RebaseTodo.Parse(text).Entries.Count);
    }

    [Fact]
    public void Reads_and_keeps_subjects_newer_git_writes_as_comments()
    {
        var todo = RebaseTodo.Parse("pick 1a2b3c4 # add b\npick 5d6e7f8 # add c # with a hash\n");

        Assert.Equal(["add b", "add c # with a hash"], todo.Entries.Select(entry => entry.Message));
        Assert.Equal("drop 1a2b3c4 # add b", (todo.Entries[0] with { Action = RebaseAction.Drop }).Format());
    }

    [Theory]
    [InlineData(@"C:\repo\.git\rebase-merge\git-rebase-todo", true)]
    [InlineData("D:/repo/.git/rebase-merge/git-rebase-todo", true)]
    [InlineData(@"C:\repo\.git\rebase-merge\git-rebase-todo.backup", false)]
    [InlineData(@"C:\repo\COMMIT_EDITMSG", false)]
    public void Knows_the_plan_file(string path, bool expected) => Assert.Equal(expected, RebaseTodo.IsTodoFile(path));
}
