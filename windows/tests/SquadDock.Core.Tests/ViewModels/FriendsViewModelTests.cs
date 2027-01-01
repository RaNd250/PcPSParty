// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Models;
using SquadDock.Core.SquadBridge;
using SquadDock.Core.Tests.SquadBridge;
using SquadDock.Core.ViewModels;
using Xunit;

namespace SquadDock.Core.Tests.ViewModels;

public class FriendsViewModelTests
{
    [Fact]
    public void Constructor_NullBridge_IsUnavailable()
    {
        var vm = new FriendsViewModel(bridge: null);

        Assert.False(vm.IsBridgeAvailable);
        Assert.Empty(vm.Friends);
        Assert.Empty(vm.Invitations);
        Assert.Contains("unavailable", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RefreshFriendsAsync_NullBridge_IsANoOp()
    {
        var vm = new FriendsViewModel(bridge: null);
        await vm.RefreshFriendsAsync();
        Assert.Empty(vm.Friends);
    }

    [Fact]
    public async Task RefreshFriendsAsync_ParsesFriendsDefensively()
    {
        var bridge = new FakeSquadBridge
        {
            Friends = new SquadBridgeJsonResult(
                """
                [
                  {"account_id":"1","online_id":"alice","online":true,"playing":"Some Game"},
                  {"account_id":"2","online_id":"bob","online":false,"playing":""},
                  {"online_id":"no-account-id"},
                  "not even an object"
                ]
                """,
                SquadBridgeError.Ok,
                null),
        };
        var vm = new FriendsViewModel(bridge);

        await vm.RefreshFriendsAsync();

        Assert.Equal(2, vm.Friends.Count);
        Assert.Equal("alice", vm.Friends[0].OnlineId);
        Assert.True(vm.Friends[0].Online);
        Assert.Equal("Some Game", vm.Friends[0].Playing);
        Assert.Equal("bob", vm.Friends[1].OnlineId);
        Assert.False(vm.Friends[1].Online);
    }

    [Fact]
    public async Task RefreshFriendsAsync_BridgeError_SurfacesErrorText_LeavesListEmpty()
    {
        var bridge = new FakeSquadBridge
        {
            Friends = new SquadBridgeJsonResult(null, SquadBridgeError.NotSignedIn, null),
        };
        var vm = new FriendsViewModel(bridge);

        await vm.RefreshFriendsAsync();

        Assert.Empty(vm.Friends);
        Assert.Contains("sign in first", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RefreshInvitationsAsync_ParsesInvitationsDefensively()
    {
        var bridge = new FakeSquadBridge
        {
            Invitations = new SquadBridgeJsonResult(
                """
                [
                  {"kind":"game","session_id":"s1","inviter":"alice","session_name":"Raid","sent":1000,"players":2,"max_players":4,"unread":true,"joining":"joinable"},
                  {"kind":"party"}
                ]
                """,
                SquadBridgeError.Ok,
                null),
        };
        var vm = new FriendsViewModel(bridge);

        await vm.RefreshInvitationsAsync();

        Assert.Single(vm.Invitations);
        Assert.Equal("game", vm.Invitations[0].Kind);
        Assert.Equal("s1", vm.Invitations[0].SessionId);
        Assert.Equal("alice", vm.Invitations[0].Inviter);
        Assert.Equal(4, vm.Invitations[0].MaxPlayers);
        Assert.True(vm.Invitations[0].Unread);
    }

    [Fact]
    public async Task InviteFriendAsync_NullBridge_IsSafeAndSetsUnavailableStatus()
    {
        var vm = new FriendsViewModel(bridge: null);
        await vm.InviteFriendAsync(new FriendInfo("1", "alice", true, string.Empty));
        Assert.Contains("unavailable", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InviteFriendAsync_Success_PassesAccountIdAndReportsSuccess()
    {
        var bridge = new FakeSquadBridge { InviteFriendsResult = SquadBridgeError.Ok };
        var vm = new FriendsViewModel(bridge);

        await vm.InviteFriendAsync(new FriendInfo("12345", "alice", true, string.Empty));

        Assert.Equal("12345", bridge.LastInvitedAccountIdsCsv);
        Assert.Contains("invited alice", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InviteFriendAsync_Failure_ReportsMappedErrorText()
    {
        var bridge = new FakeSquadBridge { InviteFriendsResult = SquadBridgeError.NotInParty };
        var vm = new FriendsViewModel(bridge);

        await vm.InviteFriendAsync(new FriendInfo("1", "alice", true, string.Empty));

        Assert.Contains("not in a party", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AcceptInvitationAsync_Success_PassesKindAndSessionId_ThenRefreshes()
    {
        var bridge = new FakeSquadBridge
        {
            AcceptInvitationResult = SquadBridgeError.Ok,
            Invitations = new SquadBridgeJsonResult("[]", SquadBridgeError.Ok, null),
        };
        var vm = new FriendsViewModel(bridge);

        await vm.AcceptInvitationAsync(new InvitationInfo("game", "s1", "alice", "Raid", 0, 1, 4, true, "joinable"));

        Assert.Equal(("game", "s1"), bridge.LastAcceptedInvitation);
        Assert.Contains("accepted invitation from alice", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(vm.Invitations);
    }

    [Fact]
    public async Task AcceptInvitationAsync_NullBridge_IsSafe()
    {
        var vm = new FriendsViewModel(bridge: null);
        await vm.AcceptInvitationAsync(new InvitationInfo("game", "s1", "alice", "Raid", 0, 1, 4, true, "joinable"));
        Assert.Contains("unavailable", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData(null)]
    public async Task RefreshFriendsAsync_MalformedJson_YieldsEmptyListNotThrow(string? malformed)
    {
        var bridge = new FakeSquadBridge
        {
            Friends = new SquadBridgeJsonResult(malformed, SquadBridgeError.Ok, null),
        };
        var vm = new FriendsViewModel(bridge);

        await vm.RefreshFriendsAsync();

        Assert.Empty(vm.Friends);
    }
}
