using System.Net;
using System.Text;
using Coder.Core.Git;

namespace Coder.Core.Tests;

public sealed class CommitAvatarsTests
{
    [Theory]
    [InlineData("https://github.com/acme/app.git", "acme/app")]
    [InlineData("https://github.com/acme/app", "acme/app")]
    [InlineData("git@github.com:acme/app.git", "acme/app")]
    [InlineData("ssh://git@github.com/acme/app.git", "acme/app")]
    [InlineData("https://user@github.com/acme/app.git", "acme/app")]
    [InlineData("https://gitlab.com/acme/app.git", null)]
    [InlineData(null, null)]
    public void Recognizes_github_remotes(string? remote, string? repository) =>
        Assert.Equal(repository, CommitAvatars.GitHubRepository(remote));

    /// <summary>A GitHub "noreply" email carries the user's id: the picture is known without asking anything.</summary>
    [Fact]
    public async Task A_noreply_email_needs_no_lookup()
    {
        var github = new FakeGitHub(HttpStatusCode.OK, "{}");
        using var http = new HttpClient(github);
        var url = await new CommitAvatars(http).AvatarUrlAsync("1234567+ada@users.noreply.github.com", "abc", null, TestContext.Current.CancellationToken);
        Assert.Equal("https://avatars.githubusercontent.com/u/1234567?s=64&v=4", url);
        Assert.Equal(0, github.Requests);
    }

    /// <summary>For a GitHub repository, GitHub says who wrote the commit; each author is looked up once.</summary>
    [Fact]
    public async Task A_github_repository_asks_github_once_per_author()
    {
        var github = new FakeGitHub(HttpStatusCode.OK, """{ "author": { "login": "ada", "avatar_url": "https://avatars.githubusercontent.com/u/42?v=4" } }""");
        using var http = new HttpClient(github);
        var avatars = new CommitAvatars(http);

        var first = await avatars.AvatarUrlAsync("ada@example.com", "abc123", "git@github.com:acme/app.git", TestContext.Current.CancellationToken);
        var again = await avatars.AvatarUrlAsync("ada@example.com", "def456", "git@github.com:acme/app.git", TestContext.Current.CancellationToken);

        Assert.Equal("https://avatars.githubusercontent.com/u/42?v=4&s=64", first);
        Assert.Equal(first, again);
        Assert.Equal(1, github.Requests);
        Assert.Equal("https://api.github.com/repos/acme/app/commits/abc123", github.LastUri);
    }

    /// <summary>Not on GitHub, or GitHub refuses (rate limit, private): no picture, so the card keeps initials.</summary>
    [Fact]
    public async Task No_picture_off_github_or_when_github_refuses()
    {
        var refusing = new FakeGitHub(HttpStatusCode.Forbidden, """{ "message": "API rate limit exceeded" }""");
        using var http = new HttpClient(refusing);
        var avatars = new CommitAvatars(http);
        Assert.Null(await avatars.AvatarUrlAsync("ada@example.com", "abc", "https://gitlab.com/acme/app.git", TestContext.Current.CancellationToken));
        Assert.Equal(0, refusing.Requests);
        Assert.Null(await avatars.AvatarUrlAsync("ada@example.com", "abc", "https://github.com/acme/app.git", TestContext.Current.CancellationToken));
    }

    private sealed class FakeGitHub(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        public string? LastUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            LastUri = request.RequestUri!.ToString();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
