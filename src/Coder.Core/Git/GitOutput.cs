using System.Text.RegularExpressions;

namespace Coder.Core.Git;

/// <summary>What a failed git command meant, said plainly: a one-line summary, and git's own output kept for details.</summary>
/// <param name="Summary">A short message for the user.</param>
/// <param name="IsConflict">Git did its part but left files with conflicts to resolve: not an error, the next step.</param>
/// <param name="ConflictedFiles">The files with conflicts, as git named them.</param>
/// <param name="Details">Git's whole output, for "Show git output".</param>
public sealed record GitOutcome(string Summary, bool IsConflict, IReadOnlyList<string> ConflictedFiles, string Details);

/// <summary>Turns git's output into a <see cref="GitOutcome"/>.</summary>
public static partial class GitOutput
{
    /// <summary>Reads git's output after a command failed.</summary>
    /// <param name="operation">What was being done, to word a conflict ("Applying the stash"); null for a general wording.</param>
    public static GitOutcome Describe(string output, string? operation = null)
    {
        var details = output.Trim();
        var conflicted = ConflictLine().Matches(details).Select(m => m.Groups["path"].Value.Trim())
            .Concat(BothModified().Matches(details).Select(m => m.Groups["path"].Value.Trim()))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (conflicted.Count > 0 || details.Contains("CONFLICT (", StringComparison.Ordinal))
        {
            var files = conflicted.Count switch
            {
                0 => "Some files",
                1 => Path.GetFileName(conflicted[0]),
                _ => $"{conflicted.Count} files",
            };
            var what = operation is { Length: > 0 } ? $"{operation} left conflicts" : "Conflicts";
            var verb = conflicted.Count == 1 ? "has" : "have";
            var summary = $"{what}: {files} {verb} changes from both sides. Open each one under Merge Changes, keep what you want, then stage it.";
            if (operation?.Contains("stash", StringComparison.OrdinalIgnoreCase) == true)
            {
                summary += " The stash is kept until you drop it.";
            }

            return new GitOutcome(summary, IsConflict: true, conflicted, details);
        }

        return new GitOutcome(FirstMeaningfulLine(details), IsConflict: false, [], details);
    }

    /// <summary>Git's first line that says something (not a hint or a blank), without "error:"/"fatal:".</summary>
    private static string FirstMeaningfulLine(string details)
    {
        foreach (var raw in details.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("hint:", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var prefix in (string[])["error: ", "fatal: ", "warning: "])
            {
                if (line.StartsWith(prefix, StringComparison.Ordinal))
                {
                    line = line[prefix.Length..];
                    break;
                }
            }

            return line.Length > 0 ? char.ToUpperInvariant(line[0]) + line[1..] : line;
        }

        return details.Length > 0 ? details : "Git couldn't do that.";
    }

    [GeneratedRegex(@"^CONFLICT \([^)]*\): (?:Merge conflict in )?(?<path>\S.*?)(?: deleted in .*)?$", RegexOptions.Multiline)]
    private static partial Regex ConflictLine();

    [GeneratedRegex(@"^\s*(?:both modified|both added|deleted by us|deleted by them|added by us|added by them):\s+(?<path>\S.*)$", RegexOptions.Multiline)]
    private static partial Regex BothModified();
}
