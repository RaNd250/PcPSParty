// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using SquadDock.Core.Psn;
using Xunit;

namespace SquadDock.Core.Tests.Psn;

public class PsnOAuthClientTests
{
    [Fact]
    public void BuildAuthorizeUrl_ContainsTheExpectedFixedParameters()
    {
        var client = new PsnOAuthClient(new FakePsnHttpTransport());
        string url = client.BuildAuthorizeUrl();
        Assert.StartsWith(PsnAuthConfig.AuthorizeUrl + "?", url);
        Assert.Contains("client_id=" + PsnAuthConfig.ClientId, url);
        Assert.Contains("response_type=code", url);
        Assert.Contains("redirect_uri=" + Uri.EscapeDataString(PsnAuthConfig.RedirectPage), url);
    }

    [Fact]
    public void BuildAuthorizeUrl_IncludesAHolePunchDuidWithTheExpectedShape()
    {
        var client = new PsnOAuthClient(new FakePsnHttpTransport());
        string url = client.BuildAuthorizeUrl();
        Match match = Regex.Match(url, "duid=(0000000700410080[0-9a-f]{32})");
        Assert.True(match.Success, $"duid not found in {url}");
    }

    [Fact]
    public void BuildAuthorizeUrl_DuidIsRandomPerCall()
    {
        var client = new PsnOAuthClient(new FakePsnHttpTransport());
        Assert.NotEqual(client.BuildAuthorizeUrl(), client.BuildAuthorizeUrl());
    }

    [Fact]
    public void ExtractRedirectCode_ValidUrl_ReturnsTheCode()
    {
        string url = PsnAuthConfig.RedirectPage + "?code=abc-123_XYZ";
        Assert.Equal("abc-123_XYZ", PsnOAuthClient.ExtractRedirectCode(url));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-url")]
    [InlineData("https://evil.example.com/remoteplay/redirect?code=abc")]
    [InlineData("http://remoteplay.dl.playstation.net/remoteplay/redirect?code=abc")]
    [InlineData("https://remoteplay.dl.playstation.net/remoteplay/redirect?code=abc#frag")]
    [InlineData("https://remoteplay.dl.playstation.net/remoteplay/redirect/extra?code=abc")]
    public void ExtractRedirectCode_RejectsAnythingThatIsNotExactlyTheSonyRedirectPage(string url)
    {
        Assert.Throws<PsnLoginException>(() => PsnOAuthClient.ExtractRedirectCode(url));
    }

    [Fact]
    public void ExtractRedirectCode_ErrorParamWithoutCode_Throws()
    {
        string url = PsnAuthConfig.RedirectPage + "?error=access_denied";
        Assert.Throws<PsnLoginException>(() => PsnOAuthClient.ExtractRedirectCode(url));
    }

    [Fact]
    public void ExtractRedirectCode_DuplicateQueryKey_Throws()
    {
        string url = PsnAuthConfig.RedirectPage + "?code=abc&code=def";
        Assert.Throws<PsnLoginException>(() => PsnOAuthClient.ExtractRedirectCode(url));
    }

    [Fact]
    public void ExtractRedirectCode_TooLong_Throws()
    {
        string url = PsnAuthConfig.RedirectPage + "?code=" + new string('a', 5000);
        Assert.Throws<PsnLoginException>(() => PsnOAuthClient.ExtractRedirectCode(url));
    }

    [Fact]
    public async Task ExchangeAuthorizationCodeAsync_Success_ReturnsTokensAndAccountId()
    {
        var transport = new FakePsnHttpTransport
        {
            Handler = request => request.Method == "POST"
                ? FakePsnHttpTransport.Json(
                    "{\"access_token\":\"tok-123\",\"refresh_token\":\"refresh-456\",\"expires_in\":3600}")
                : FakePsnHttpTransport.Json("{\"user_id\":\"1\"}"),
        };
        var clock = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var client = new PsnOAuthClient(transport, () => clock);

        PsnTokens tokens = await client.ExchangeAuthorizationCodeAsync(PsnAuthConfig.RedirectPage + "?code=abc123");

        Assert.Equal("tok-123", tokens.AccessToken);
        Assert.Equal("refresh-456", tokens.RefreshToken);
        Assert.Equal(clock.ToUnixTimeSeconds() + 3600, tokens.ExpiresAtUnixSeconds);
        Assert.Equal("AQAAAAAAAAA=", tokens.AccountId);
        Assert.Equal(2, transport.Requests.Count);
        Assert.Equal(PsnAuthConfig.TokenUrl, transport.Requests[0].Url);
        Assert.StartsWith(PsnAuthConfig.TokenUrl + "/", transport.Requests[1].Url);
    }

    [Fact]
    public async Task ExchangeAuthorizationCodeAsync_HttpError_Throws()
    {
        var transport = new FakePsnHttpTransport
        {
            Handler = _ => new PsnHttpResponse(500, "application/json", Array.Empty<byte>()),
        };
        var client = new PsnOAuthClient(transport);
        await Assert.ThrowsAsync<PsnLoginException>(
            () => client.ExchangeAuthorizationCodeAsync(PsnAuthConfig.RedirectPage + "?code=abc"));
    }

    [Fact]
    public async Task ExchangeAuthorizationCodeAsync_OAuthErrorField_ThrowsWithTheSanitizedCode()
    {
        var transport = new FakePsnHttpTransport
        {
            Handler = _ => FakePsnHttpTransport.Json("{\"error\":\"invalid_grant\"}"),
        };
        var client = new PsnOAuthClient(transport);
        PsnLoginException ex = await Assert.ThrowsAsync<PsnLoginException>(
            () => client.ExchangeAuthorizationCodeAsync(PsnAuthConfig.RedirectPage + "?code=abc"));
        Assert.Contains("invalid_grant", ex.Message);
    }

    [Fact]
    public async Task ExchangeAuthorizationCodeAsync_NonJsonContentType_Throws()
    {
        var transport = new FakePsnHttpTransport
        {
            Handler = _ => new PsnHttpResponse(200, "text/html",
                System.Text.Encoding.UTF8.GetBytes("<html></html>")),
        };
        var client = new PsnOAuthClient(transport);
        await Assert.ThrowsAsync<PsnLoginException>(
            () => client.ExchangeAuthorizationCodeAsync(PsnAuthConfig.RedirectPage + "?code=abc"));
    }

    [Fact]
    public async Task ExchangeAuthorizationCodeAsync_MalformedJson_Throws()
    {
        var transport = new FakePsnHttpTransport { Handler = _ => FakePsnHttpTransport.Json("not-json") };
        var client = new PsnOAuthClient(transport);
        await Assert.ThrowsAsync<PsnLoginException>(
            () => client.ExchangeAuthorizationCodeAsync(PsnAuthConfig.RedirectPage + "?code=abc"));
    }

    [Fact]
    public async Task ExchangeAuthorizationCodeAsync_DuplicateJsonKey_Throws()
    {
        var transport = new FakePsnHttpTransport
        {
            Handler = _ => FakePsnHttpTransport.Json(
                "{\"access_token\":\"a\",\"access_token\":\"b\",\"expires_in\":10}"),
        };
        var client = new PsnOAuthClient(transport);
        await Assert.ThrowsAsync<PsnLoginException>(
            () => client.ExchangeAuthorizationCodeAsync(PsnAuthConfig.RedirectPage + "?code=abc"));
    }

    [Theory]
    [InlineData("{\"access_token\":\"tok\",\"expires_in\":0}")]
    [InlineData("{\"access_token\":\"tok\",\"expires_in\":86401}")]
    [InlineData("{\"access_token\":\"tok\",\"expires_in\":3.5}")]
    [InlineData("{\"access_token\":\"tok\",\"expires_in\":\"3600\"}")]
    [InlineData("{\"access_token\":\"tok\"}")]
    public async Task ExchangeAuthorizationCodeAsync_InvalidExpiresIn_Throws(string tokenJson)
    {
        var transport = new FakePsnHttpTransport { Handler = _ => FakePsnHttpTransport.Json(tokenJson) };
        var client = new PsnOAuthClient(transport);
        await Assert.ThrowsAsync<PsnLoginException>(
            () => client.ExchangeAuthorizationCodeAsync(PsnAuthConfig.RedirectPage + "?code=abc"));
    }

    [Fact]
    public async Task ExchangeAuthorizationCodeAsync_InvalidUserIdInAccountResponse_Throws()
    {
        var transport = new FakePsnHttpTransport
        {
            Handler = request => request.Method == "POST"
                ? FakePsnHttpTransport.Json("{\"access_token\":\"tok\",\"expires_in\":10}")
                : FakePsnHttpTransport.Json("{\"user_id\":\"not-a-number\"}"),
        };
        var client = new PsnOAuthClient(transport);
        await Assert.ThrowsAsync<PsnLoginException>(
            () => client.ExchangeAuthorizationCodeAsync(PsnAuthConfig.RedirectPage + "?code=abc"));
    }

    [Fact]
    public async Task RefreshAsync_Success_KeepsThePriorRefreshTokenWhenTheResponseOmitsIt()
    {
        var transport = new FakePsnHttpTransport
        {
            Handler = _ => FakePsnHttpTransport.Json("{\"access_token\":\"new-access\",\"expires_in\":1800}"),
        };
        var clock = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var client = new PsnOAuthClient(transport, () => clock);
        var current = new PsnTokens("old-access", "old-refresh", 0, "acct");

        PsnTokens refreshed = await client.RefreshAsync(current);

        Assert.Equal("new-access", refreshed.AccessToken);
        Assert.Equal("old-refresh", refreshed.RefreshToken);
        Assert.Equal(clock.ToUnixTimeSeconds() + 1800, refreshed.ExpiresAtUnixSeconds);
        Assert.Equal("acct", refreshed.AccountId);
        Assert.Single(transport.Requests);
        Assert.Equal(PsnAuthConfig.TokenUrl, transport.Requests[0].Url);
    }

    [Fact]
    public async Task RefreshAsync_NoRefreshToken_ThrowsWithoutCallingTheTransport()
    {
        var transport = new FakePsnHttpTransport();
        var client = new PsnOAuthClient(transport);
        var current = new PsnTokens("access", null, 0, null);

        await Assert.ThrowsAsync<PsnLoginException>(() => client.RefreshAsync(current));

        Assert.Empty(transport.Requests);
    }
}
