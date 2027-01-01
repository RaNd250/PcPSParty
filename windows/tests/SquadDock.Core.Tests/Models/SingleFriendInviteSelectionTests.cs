// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Models;
using SquadDock.Core.SquadBridge;
using SquadDock.Core.Tests.SquadBridge;
using SquadDock.Core.Tests.ViewModels;
using SquadDock.Core.ViewModels;
using Xunit;

namespace SquadDock.Core.Tests.Models;

public sealed class SingleFriendInviteSelectionTests
{
    private readonly FriendInfo _a = new("7", "alice", true, "");
    private readonly FriendInfo _b = new("9", "bob", true, "");
    [Fact] public void OnlyClickedFriendSurvivesConfirmationAndReordering()
    {
        var selection = SingleFriendInviteSelection.Create("party", _b, [_a, _b])!;
        Assert.Null(selection.ResolveConfirmed(false, "party", [_a, _b]));
        Assert.Equal(_b, selection.ResolveConfirmed(true, "party", [_b, _a]));
        Assert.Null(selection.ResolveConfirmed(true, "different-party", [_a, _b]));
        Assert.Null(selection.ResolveConfirmed(true, "party", [_a]));
        Assert.Null(selection.ResolveConfirmed(true, "party", [_a, _b with { OnlineId = "renamed" }]));
        Assert.Null(selection.ResolveConfirmed(true, "party", [_a, _b, _b]));
    }
    [Fact] public async Task ConfirmedContextTargetUsesExistingInviteActionForExactlyOneFriend()
    {
        var bridge = new FakeSquadBridge { SignedIn = true, Status = PartyStateRegressionTests.ActiveStatus,
            Friends = new SquadBridgeJsonResult("""[{"account_id":"7","online_id":"alice","online":true},{"account_id":"9","online_id":"bob","online":true}]""", SquadBridgeError.Ok, null) };
        var account = new AccountViewModel(bridge); var party = new PartyViewModel(bridge); var friends = new FriendsViewModel(bridge);
        await account.RefreshAsync(); await party.RefreshAsync(); await friends.RefreshFriendsAsync();
        var selection = SingleFriendInviteSelection.Create(party.PartyId, friends.Friends[1], friends.Friends)!;
        Assert.NotNull(selection); Assert.Equal(0, bridge.InviteCallCount);
        Assert.Null(selection.ResolveConfirmed(false, party.PartyId, friends.Friends));
        FriendInfo? selected = selection.ResolveConfirmed(true, party.PartyId, friends.Friends);
        Assert.NotNull(selected); Assert.True(await friends.InviteFriendsAsync(new[] { selected! }, account, party));
        Assert.Equal(1, bridge.InviteCallCount); Assert.Equal("9", bridge.LastInvitedAccountIdsCsv);
    }
    [Fact] public void StaleUnknownOrMalformedFriendCannotOpenConfirmation()
    {
        Assert.Null(SingleFriendInviteSelection.Create(null, _b, [_a, _b]));
        Assert.Null(SingleFriendInviteSelection.Create("party", _b, [_a]));
        Assert.Null(SingleFriendInviteSelection.Create("party", _b, [_a, _b, _b]));
        Assert.Null(SingleFriendInviteSelection.Create("party", _b with { AccountId = "x" }, [_a, _b]));
    }
}
