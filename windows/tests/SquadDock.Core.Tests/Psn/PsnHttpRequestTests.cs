// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Psn;
using Xunit;

namespace SquadDock.Core.Tests.Psn;

public class PsnHttpRequestTests
{
    [Fact]
    public void ToString_NeverContainsQueryStringSecretsOrHeaderValues()
    {
        var request = new PsnHttpRequest(
            "GET",
            "https://ca.account.sony.com/api/authz/v3/oauth/authorize?code=secret-auth-code&duid=secret-duid",
            new[] { new KeyValuePair<string, string>("Authorization", "Bearer secret-bearer-token") },
            Body: new byte[] { 1, 2, 3 });

        string text = request.ToString();

        Assert.DoesNotContain("secret-auth-code", text);
        Assert.DoesNotContain("secret-duid", text);
        Assert.DoesNotContain("secret-bearer-token", text);
        Assert.DoesNotContain("Bearer", text);
        Assert.Contains("ca.account.sony.com", text);
        Assert.Contains("GET", text);
    }

    [Fact]
    public void ToString_WithAnUnparsableUrl_StillRedactsWithoutThrowing()
    {
        var request = new PsnHttpRequest("POST", "not a url ?code=secret-value", Array.Empty<KeyValuePair<string, string>>());

        string text = request.ToString();

        Assert.DoesNotContain("secret-value", text);
    }

    /// <summary>
    /// Mirrors the exact request shape PsnOAuthClient.FetchUserIdAsync builds:
    /// the access token is embedded in the URL *path*, not the query string,
    /// so ToString() must not merely redact query parameters.
    /// </summary>
    [Fact]
    public void ToString_WithAccessTokenInTheUrlPath_NeverContainsTheToken()
    {
        const string accessToken = "secret-access-token";
        string url = $"{PsnAuthConfig.TokenUrl}/{Uri.EscapeDataString(accessToken)}";
        var request = new PsnHttpRequest(
            "GET",
            url,
            new[]
            {
                new KeyValuePair<string, string>("Authorization", "Basic secret-basic-auth"),
                new KeyValuePair<string, string>("Accept", "application/json"),
            });

        string text = request.ToString();

        Assert.DoesNotContain(accessToken, text);
        Assert.DoesNotContain("secret-basic-auth", text);
        Assert.DoesNotContain(new Uri(PsnAuthConfig.TokenUrl).AbsolutePath, text);
        Assert.Contains(new Uri(PsnAuthConfig.TokenUrl).Host, text);
    }
}
