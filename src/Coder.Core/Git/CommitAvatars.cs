using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Coder.Core.Git;

/// <summary>
/// Commit authors' pictures, as VS Code shows them in blame: GitHub's "noreply" emails carry the user's id, so
/// their picture's address is known at once; for a repository whose remote is on GitHub, GitHub is asked who
/// wrote the commit. Answers (and misses) are kept per author, so each is looked up once. Null means "no
/// picture": offline, not on GitHub, or GitHub's rate limit; the card then shows initials.
/// </summary>
public sealed partial class CommitAvatars(HttpClient http)
{
    private const int Size = 64; // 32 px at 200% scaling

    private readonly ConcurrentDictionary<string, Task<string?>> _known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The address of the author's picture, or null.</summary>
    /// <param name="remoteUrl">The repository's remote (origin), to ask GitHub; null when there is none.</param>
    public Task<string?> AvatarUrlAsync(string email, string hash, string? remoteUrl, CancellationToken cancellationToken = default)
    {
        if (NoReply().Match(email) is { Success: true } noreply)
        {
            return Task.FromResult<string?>($"https://avatars.githubusercontent.com/u/{noreply.Groups["id"].Value}?s={Size}&v=4");
        }

        if (GitHubRepository(remoteUrl) is not { } repository || email.Length == 0)
        {
            return Task.FromResult<string?>(null);
        }

        return _known.GetOrAdd(email, _ => LookUpAsync(repository, hash, cancellationToken));
    }

    /// <summary>"owner/name" when the remote is on github.com (https or ssh), else null.</summary>
    public static string? GitHubRepository(string? remoteUrl) =>
        remoteUrl is not null && GitHubRemote().Match(remoteUrl.Trim()) is { Success: true } match
            ? $"{match.Groups["owner"].Value}/{match.Groups["name"].Value}"
            : null;

    private async Task<string?> LookUpAsync(string repository, string hash, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}/commits/{hash}");
            request.Headers.UserAgent.ParseAdd("SemiCoder");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null; // private repository, rate limit, or not pushed
            }

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            return json.RootElement.TryGetProperty("author", out var author) && author.ValueKind == JsonValueKind.Object
                   && author.TryGetProperty("avatar_url", out var url) && url.GetString() is { Length: > 0 } address
                ? address + (address.Contains('?', StringComparison.Ordinal) ? "&" : "?") + $"s={Size}"
                : null;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            return null; // offline: initials, and no new lookup for this author this session
        }
    }

    [GeneratedRegex(@"^(?<id>\d+)\+[^@]+@users\.noreply\.github\.com$", RegexOptions.IgnoreCase)]
    private static partial Regex NoReply();

    [GeneratedRegex(@"^(?:https?://(?:[^@/]+@)?github\.com/|git@github\.com:|ssh://git@github\.com/)(?<owner>[^/]+)/(?<name>[^/]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubRemote();
}
