// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Models;
using SquadDock.Core.SquadBridge;
using SquadDock.Core.Tests.SquadBridge;
using SquadDock.Core.ViewModels;
using Xunit;
namespace SquadDock.Core.Tests.ViewModels;

public sealed class PartyStateRegressionTests
{
    // Exact legacy native serializer output: one missing outer final brace.
    public const string ActiveStatus = """{"signed_in":true,"microphone_enabled":false,"party":{"stage":"connecting","party_id":"42","microphone_muted":true,"problem":null,"members":[{"account_id":"7","online_id":"SyntheticOne","you":false,"talking":false,"muted":true}]}""";
    private const string StartingStatus = """{"signed_in":true,"microphone_enabled":false,"party":{"stage":"joining","party_id":"","microphone_muted":true,"problem":null,"members":[]}""";
    private const string FriendFixture = """[{"account_id":"7","online_id":"SyntheticOne","online":true,"playing":"","avatar_url":"https://psnobj.prod.dl.playstation.net/fixture.png"},{"account_id":"8","online_id":"SyntheticTwo","online":false,"playing":"","avatar_url":""},{"account_id":"9","online_id":"SyntheticThree","online":true,"playing":"","avatar_url":""},{"account_id":"10","online_id":"SyntheticFour","online":true,"playing":"","avatar_url":""}]""";

    [Fact]
    public async Task ActualLegacyCreateSequenceKeepsAccountAndPartyAndInvitesSelectedIdsOnly()
    {
        var bridge = new FakeSquadBridge { SignedIn = true, Status = """{"signed_in":true,"microphone_enabled":false,"party":null}""", StatusAfterCreate = StartingStatus, Friends = new(FriendFixture, SquadBridgeError.Ok, null) };
        var account = new AccountViewModel(bridge); var party = new PartyViewModel(bridge); var friends = new FriendsViewModel(bridge);
        await account.RefreshAsync(); await party.RefreshAsync(); await friends.RefreshFriendsAsync();
        Assert.True(account.IsSignedIn); Assert.Equal(4, friends.Friends.Count); Assert.False(party.CanInvite);
        await party.CreateAsync(); await account.RefreshAsync();
        Assert.Equal(1, bridge.StartPartyCount); Assert.True(account.IsSignedIn); Assert.True(party.InParty); Assert.False(party.CanInvite); Assert.Null(party.PartyId);
        bridge.Status = ActiveStatus; await party.RefreshAsync(); await account.RefreshAsync();
        Assert.True(account.IsSignedIn); Assert.Equal("42", party.PartyId); Assert.True(party.CanInvite); Assert.False(party.IsLive);
        party.MergeFriendAvatars(friends.Friends); Assert.NotNull(party.Members[0].AvatarUrl);
        Assert.Equal(0, bridge.InviteCallCount);
        Assert.True(await friends.InviteFriendsAsync(new[] { friends.Friends[0], friends.Friends[1], friends.Friends[0] }, account, party));
        Assert.Equal("7,8", bridge.LastInvitedAccountIdsCsv); Assert.Equal(1, bridge.InviteCallCount);
        Assert.Contains("2 selected", friends.StatusMessage);
        bridge.Status = ActiveStatus.Replace("connecting", "live"); await party.RefreshAsync(); Assert.True(party.IsLive);
    }

    [Fact]
    public async Task VerifiedPartyChangeAndInvalidFriendSelectionNeverInvokeNativeInvite()
    {
        var bridge = new FakeSquadBridge { SignedIn = true, Status = ActiveStatus, Friends = new(FriendFixture, SquadBridgeError.Ok, null) };
        var account = new AccountViewModel(bridge); var party = new PartyViewModel(bridge); var friends = new FriendsViewModel(bridge);
        await account.RefreshAsync(); await party.RefreshAsync(); await friends.RefreshFriendsAsync();
        Assert.False(await friends.InviteFriendsAsync(Array.Empty<FriendInfo>(), account, party));
        Assert.False(await friends.InviteFriendsAsync(new[] { new FriendInfo("999", "not selected", true, "") }, account, party));
        bridge.Status = ActiveStatus.Replace("42", "99");
        Assert.False(await friends.InviteFriendsAsync(new[] { friends.Friends[0] }, account, party));
        Assert.Equal(0, bridge.InviteCallCount);
    }

    [Theory]
    [InlineData("{\"signed_in\":true,\"microphone_enabled\":false,\"party\":{\"stage\":\"live\",\"party_id\":\"42\",\"members\":[]}")]
    [InlineData("{\"signed_in\":true,\"microphone_enabled\":false,\"party\":{\"stage\":\"live\",\"party_id\":\"42\",\"microphone_muted\":true,\"problem\":null,\"members\":[")]
    [InlineData(null)]
    public void ArbitraryTruncationOrWrongShapeFailsClosed(string? status)
    {
        var bridge = new FakeSquadBridge { SignedIn = true }; var account = new AccountViewModel(bridge); var party = new PartyViewModel(bridge);
        account.ApplyStatusJson(ActiveStatus); party.ApplyStatusJson(ActiveStatus); Assert.True(party.CanInvite);
        account.ApplyStatusJson(status); party.ApplyStatusJson(status);
        Assert.False(account.IsSignedIn); Assert.False(party.CanInvite); Assert.False(party.IsLive);
    }

    [Fact]
    public async Task DisconnectClearsRosterAndDeniesInvite()
    {
        var bridge = new FakeSquadBridge { SignedIn = true, Status = ActiveStatus, Friends = new(FriendFixture, SquadBridgeError.Ok, null) };
        var account = new AccountViewModel(bridge); var party = new PartyViewModel(bridge); var friends = new FriendsViewModel(bridge);
        await account.RefreshAsync(); await party.RefreshAsync(); await friends.RefreshFriendsAsync();
        bridge.Status = """{"signed_in":false,"microphone_enabled":false,"party":null}""";
        await account.RefreshAsync(); await party.RefreshAsync(); Assert.Empty(party.Members);
        Assert.False(await friends.InviteFriendsAsync(new[] { friends.Friends[0] }, account, party)); Assert.Equal(0, bridge.InviteCallCount);
    }
}
