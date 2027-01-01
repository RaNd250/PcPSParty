// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.SquadBridge;
using Xunit;

namespace SquadDock.Core.Tests.SquadBridge;

public class SquadBridgeJsonResultTests
{
    [Fact]
    public void ToString_NeverContainsTheQrApprovalUrlOrUserCode()
    {
        var result = new SquadBridgeJsonResult(
            "{\"approval_url\":\"https://secret.example/approve?code=secret-qr-user-code\"}",
            SquadBridgeError.Ok,
            null);

        string text = result.ToString();

        Assert.DoesNotContain("secret-qr-user-code", text);
        Assert.DoesNotContain("secret.example", text);
        Assert.Contains("Ok", text);
    }

    [Fact]
    public void ToString_OnFailure_RedactsTheNativeMessageButKeepsTheErrorCode()
    {
        var result = new SquadBridgeJsonResult(null, SquadBridgeError.PsnFailed, "secret diagnostic detail");

        string text = result.ToString();

        Assert.DoesNotContain("secret diagnostic detail", text);
        Assert.Contains("PsnFailed", text);
    }
}
