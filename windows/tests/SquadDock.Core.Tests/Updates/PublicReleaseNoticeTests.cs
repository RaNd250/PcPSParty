// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Text.Json;
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class PublicReleaseNoticeTests
{
    private static Version Running => GitHubUpdate.ParseVersion("2027.1.10.0");
    private static byte[] List(params object[] entries) => JsonSerializer.SerializeToUtf8Bytes(entries);
    private static object Release(string version = "2027.1.11.0", int? beta = 5, bool draft = false,
        string? tagOverride = null, string? nameOverride = null, string host = "github.com",
        string repo = GitHubUpdate.Repository, long size = 123456, string state = "uploaded")
    {
        string tag = tagOverride ?? $"v{version}{(beta.HasValue ? $"-beta.{beta}" : "")}";
        string name = nameOverride ?? $"Squadock-{version}-Windows-x64{(beta.HasValue ? "-UNSIGNED-BETA" : "")}-Setup.exe";
        return new
        {
            draft, prerelease = beta.HasValue, tag_name = tag, html_url = "https://evil.example/ignored",
            assets = new[] { new { name, size, state, browser_download_url = $"https://{host}/{repo}/releases/download/{tag}/{name}" } }
        };
    }

    [Fact]
    public void NewBetaUsesOnlyConstructedOfficialReleaseLinkAndNeverStageCandidate()
    {
        var notice = GitHubUpdate.ParsePublicReleases(List(Release()), Running);
        Assert.Equal(UpdateStatus.NewPublicWindowsRelease, notice.Status);
        Assert.Equal(new Version(2027, 1, 11, 0), notice.LatestVersion);
        Assert.Equal(5, notice.BetaNumber);
        Assert.Equal("https://github.com/RaNd250/squadock/releases/tag/v2027.1.11.0-beta.5", notice.ReleasePage!.AbsoluteUri);
        Assert.Null(notice.Candidate);
        Assert.Contains("Automatic installation is disabled", notice.Message);
        Assert.Contains("Beta 5", notice.Message);
    }

    [Fact]
    public void SortsVersionsAndBetaOrdinalsIgnoringDraftsMacAndUnknownTags()
    {
        var notice = GitHubUpdate.ParsePublicReleases(List(
            Release("2027.1.99.0", draft: true),
            Release("2027.1.50.0", nameOverride: "Squadock-macOS-arm64.dmg"),
            Release("2027.1.40.0", tagOverride: "nightly"),
            Release("2027.1.12.0", 2),
            Release("2027.1.11.0", 99),
            Release("2027.1.12.0", 10)), Running);
        Assert.Equal(new Version(2027, 1, 12, 0), notice.LatestVersion);
        Assert.Equal(10, notice.BetaNumber);
        Assert.Null(notice.Candidate);
    }

    [Fact]
    public void StableWinsSameNumericVersionButStillHasNoPublicNoticeCandidate()
    {
        var notice = GitHubUpdate.ParsePublicReleases(List(Release(beta: 9), Release(beta: null)), Running);
        Assert.Null(notice.BetaNumber);
        Assert.Equal("https://github.com/RaNd250/squadock/releases/tag/v2027.1.11.0", notice.ReleasePage!.AbsoluteUri);
        Assert.Null(notice.Candidate);
    }

    [Fact]
    public void NeverOffersOlderOrSameNumericVersionWithUnknownInstalledBetaOrdinal()
    {
        var notice = GitHubUpdate.ParsePublicReleases(List(Release("2027.1.10.0", 99), Release("2027.1.9.0")), Running);
        Assert.Equal(UpdateStatus.PublicUpToDate, notice.Status);
        Assert.Null(notice.ReleasePage);
        Assert.Null(notice.Candidate);
    }

    [Fact]
    public void NoPublicWindowsReleaseMeansNoNotificationOrCandidate()
    {
        var notice = GitHubUpdate.ParsePublicReleases(List(Release(draft: true), Release(nameOverride: "macos.dmg")), Running);
        Assert.Equal(UpdateStatus.NoPublicWindowsRelease, notice.Status);
        Assert.Null(notice.ReleasePage);
        Assert.Null(notice.Candidate);
    }

    [Theory]
    [InlineData("github.com.evil.example", "RaNd250/squadock", 123456, "uploaded")]
    [InlineData("github.com", "different/squadock", 123456, "uploaded")]
    [InlineData("github.com", "RaNd250/squadock", 0, "uploaded")]
    [InlineData("github.com", "RaNd250/squadock", 536870913, "uploaded")]
    [InlineData("github.com", "RaNd250/squadock", 123456, "new")]
    public void RejectsUntrustedOrInvalidAssetMetadata(string host, string repo, long size, string state)
        => Assert.Throws<InvalidDataException>(() => GitHubUpdate.ParsePublicReleases(List(Release(host: host, repo: repo, size: size, state: state)), Running));

    [Fact]
    public async Task DiscoveryContactsExactlyOnePublicMetadataEndpointAndNoAssets()
    {
        var handler = new MetadataHandler(List(Release()));
        using var updater = new GitHubUpdate(handler, null, null);
        var notice = await updater.ProbePublicAsync(Running.ToString());
        Assert.False(updater.CanStage);
        Assert.Null(notice.Candidate);
        Assert.Equal(new[] { GitHubUpdate.PublicReleasesEndpoint }, handler.Requests);
        Assert.Equal("https://api.github.com/repos/RaNd250/squadock/releases?per_page=30", GitHubUpdate.PublicReleasesEndpoint);
    }

    [Fact]
    public async Task MetadataRedirectIsRejectedRatherThanFollowed()
    {
        var handler = new MetadataHandler(List(Release()), redirect: true);
        using var updater = new GitHubUpdate(handler, null, null);
        await Assert.ThrowsAnyAsync<Exception>(() => updater.ProbePublicAsync(Running.ToString()));
        Assert.Single(handler.Requests);
    }

    private sealed class MetadataHandler(byte[] json, bool redirect = false) : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            Assert.Equal(HttpMethod.Get, request.Method);
            var response = new HttpResponseMessage(redirect ? HttpStatusCode.Redirect : HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(json)
            };
            if (redirect) response.Headers.Location = new Uri("https://evil.example/releases");
            return Task.FromResult(response);
        }
    }
}
