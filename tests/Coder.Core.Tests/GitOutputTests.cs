using Coder.Core.Git;

namespace Coder.Core.Tests;

public sealed class GitOutputTests
{
    /// <summary>A stash pop that conflicted, as git printed it (a user's real output): a plain next step, not a wall of red.</summary>
    [Fact]
    public void A_conflicted_stash_pop_becomes_a_next_step()
    {
        const string output = """
            Auto-merging apps/vems-customer-portal/src/environments/environment.ts
            CONFLICT (content): Merge conflict in apps/vems-customer-portal/src/environments/environment.ts
            Auto-merging apps/vmes/src/environments/environment.ts
            CONFLICT (content): Merge conflict in apps/vmes/src/environments/environment.ts
            On branch development
            Your branch is up to date with 'origin/development'.

            Unmerged paths:
              (use "git restore --staged <file>..." to unstage)
              (use "git add <file>..." to mark resolution)
            	both modified:   apps/vems-customer-portal/src/environments/environment.ts
            	both modified:   apps/vmes/src/environments/environment.ts

            no changes added to commit (use "git add" and/or "git commit -a")
            """;

        var outcome = GitOutput.Describe(output, "Popping stash");

        Assert.True(outcome.IsConflict);
        Assert.Equal(["apps/vems-customer-portal/src/environments/environment.ts", "apps/vmes/src/environments/environment.ts"], outcome.ConflictedFiles);
        Assert.StartsWith("Popping stash left conflicts: 2 files have changes from both sides.", outcome.Summary, StringComparison.Ordinal);
        Assert.Contains("Merge Changes", outcome.Summary, StringComparison.Ordinal);
        Assert.EndsWith("The stash is kept until you drop it.", outcome.Summary, StringComparison.Ordinal);
        Assert.Equal(output.Trim(), outcome.Details);
    }

    [Fact]
    public void One_conflicted_file_is_named()
    {
        var outcome = GitOutput.Describe("CONFLICT (content): Merge conflict in src/app.cs\nAutomatic merge failed; fix conflicts and then commit the result.", "Pulling");
        Assert.True(outcome.IsConflict);
        Assert.StartsWith("Pulling left conflicts: app.cs has changes", outcome.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain("stash", outcome.Summary, StringComparison.Ordinal);
    }

    /// <summary>Other failures keep git's first real line, without "error:"/"fatal:" or hints.</summary>
    [Fact]
    public void Other_failures_keep_the_first_line_that_says_something()
    {
        var outcome = GitOutput.Describe("hint: Updates were rejected because the tip of your current branch is behind\nerror: failed to push some refs to 'origin'\nhint: Integrate the remote changes");
        Assert.False(outcome.IsConflict);
        Assert.Equal("Failed to push some refs to 'origin'", outcome.Summary);
        Assert.Empty(outcome.ConflictedFiles);

        Assert.Equal("Not a git repository (or any of the parent directories): .git", GitOutput.Describe("fatal: not a git repository (or any of the parent directories): .git").Summary);
    }
}
