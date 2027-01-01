// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Psn;
using Xunit;

namespace SquadDock.Core.Tests.Psn;

public class PsnTokensTests
{
    [Fact]
    public void ToString_NeverContainsTheAccessOrRefreshToken()
    {
        var tokens = new PsnTokens(
            AccessToken: "super-secret-access-token-value",
            RefreshToken: "super-secret-refresh-token-value",
            ExpiresAtUnixSeconds: 1234567890,
            AccountId: "AQAAAAAAAAA=");

        string text = tokens.ToString();

        Assert.DoesNotContain("super-secret-access-token-value", text);
        Assert.DoesNotContain("super-secret-refresh-token-value", text);
        Assert.DoesNotContain("AQAAAAAAAAA=", text);
        Assert.Contains("1234567890", text);
    }

    [Fact]
    public void ToString_WithNoRefreshToken_StillRedactsTheAccessToken()
    {
        var tokens = new PsnTokens("another-secret-access-token", null, 42, null);

        string text = tokens.ToString();

        Assert.DoesNotContain("another-secret-access-token", text);
    }
}
