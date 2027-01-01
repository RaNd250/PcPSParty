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
}
