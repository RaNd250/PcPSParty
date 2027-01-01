// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Psn;
using Xunit;

namespace SquadDock.Core.Tests.Psn;

public class PsnAccountIdTests
{
    [Theory]
    [InlineData("1")]
    [InlineData("1000000000000000")]
    [InlineData("9223372036854775807")] // long.MaxValue
    public void FromUserId_RoundTripsThroughToUserId(string userId)
    {
        string accountId = PsnAccountId.FromUserId(userId);
        Assert.Equal(userId, PsnAccountId.ToUserId(accountId));
    }

    [Fact]
    public void FromUserId_KnownVector_MatchesChiakiNgLittleEndianBase64()
    {
        // user_id 1 as 8 little-endian bytes is 01 00 00 00 00 00 00 00.
        Assert.Equal("AQAAAAAAAAA=", PsnAccountId.FromUserId("1"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData("12345678901234567890")] // 20 digits: longer than the header's 1..19 digit shape
    [InlineData("9999999999999999999")] // 19 digits but >= 2^63, overflows a signed 64-bit value
    public void FromUserId_RejectsInvalidInput(string userId)
    {
        Assert.Throws<PsnLoginException>(() => PsnAccountId.FromUserId(userId));
    }

    [Theory]
    [InlineData("not-base64!")]
    [InlineData("AQ==")] // decodes to 1 byte, not the required 8
    [InlineData("AAAAAAAAAAA=")] // decodes to 8 bytes of all zero -> value 0, rejected like Python's `0 < value`
    public void ToUserId_RejectsMalformedOrOutOfRangeAccountIds(string accountId)
    {
        Assert.Throws<PsnLoginException>(() => PsnAccountId.ToUserId(accountId));
    }
}
