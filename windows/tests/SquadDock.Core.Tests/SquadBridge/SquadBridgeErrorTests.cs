// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.SquadBridge;
using Xunit;

namespace SquadDock.Core.Tests.SquadBridge;

public class SquadBridgeErrorTests
{
    [Theory]
    [InlineData(0, SquadBridgeError.Ok)]
    [InlineData(-1, SquadBridgeError.NotOpen)]
    [InlineData(-2, SquadBridgeError.Internal)]
    [InlineData(-3, SquadBridgeError.InvalidArg)]
    [InlineData(-4, SquadBridgeError.NotSignedIn)]
    [InlineData(-5, SquadBridgeError.SignInRejected)]
    [InlineData(-6, SquadBridgeError.SignInFailed)]
    [InlineData(-7, SquadBridgeError.PartyUnavailable)]
    [InlineData(-8, SquadBridgeError.InvalidParty)]
    [InlineData(-9, SquadBridgeError.JoinRefused)]
    [InlineData(-10, SquadBridgeError.NotInParty)]
    [InlineData(-11, SquadBridgeError.AlreadyInParty)]
    [InlineData(-12, SquadBridgeError.MicDisabled)]
    [InlineData(-13, SquadBridgeError.PsnFailed)]
    [InlineData(-14, SquadBridgeError.Busy)]
    [InlineData(-15, SquadBridgeError.ConsoleUnavailable)]
    public void ToSquadBridgeError_MatchesTheNativeHeader(int code, SquadBridgeError expected)
    {
        Assert.Equal(expected, code.ToSquadBridgeError());
    }

    [Fact]
    public void ToSquadBridgeError_UnknownNegativeCode_MapsToInternal()
    {
        Assert.Equal(SquadBridgeError.Internal, (-999).ToSquadBridgeError());
    }

    [Fact]
    public void Ok_IsOk_ButNothingElseIs()
    {
        Assert.True(SquadBridgeError.Ok.IsOk());
        foreach (SquadBridgeError error in Enum.GetValues<SquadBridgeError>())
        {
            if (error != SquadBridgeError.Ok)
            {
                Assert.False(error.IsOk());
            }
        }
    }

    [Fact]
    public void ToErrorText_IsNeverEmptyForAnyDeclaredCode()
    {
        foreach (SquadBridgeError error in Enum.GetValues<SquadBridgeError>())
        {
            Assert.False(string.IsNullOrWhiteSpace(error.ToErrorText()));
        }
    }
}
