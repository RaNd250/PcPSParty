// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Models;

/// <summary>Local confirmation snapshot for one context-clicked friend. Never sends anything.</summary>
public sealed class SingleFriendInviteSelection
{
    private readonly string _partyId, _accountId, _onlineId;
    private SingleFriendInviteSelection(string partyId, FriendInfo friend)
    { _partyId = partyId; _accountId = friend.AccountId; _onlineId = friend.OnlineId; }
    private static FriendInfo? Resolve(FriendInfo[] matches, string onlineId) =>
        matches.Length == 1 && string.Equals(matches[0].OnlineId, onlineId, StringComparison.Ordinal) ? matches[0] : null;
    public static SingleFriendInviteSelection? Create(string? partyId, FriendInfo clicked, IReadOnlyList<FriendInfo> current)
    {
        if (string.IsNullOrWhiteSpace(partyId) || string.IsNullOrWhiteSpace(clicked.AccountId) ||
            !clicked.AccountId.All(char.IsAsciiDigit) || string.IsNullOrWhiteSpace(clicked.OnlineId)) return null;
        return Resolve(current.Where(f => f.AccountId == clicked.AccountId).ToArray(), clicked.OnlineId) is null ? null : new(partyId, clicked);
    }
    public FriendInfo? ResolveConfirmed(bool confirmed, string? partyId, IReadOnlyList<FriendInfo> current) =>
        confirmed && partyId == _partyId ? Resolve(current.Where(f => f.AccountId == _accountId).ToArray(), _onlineId) : null;
}
