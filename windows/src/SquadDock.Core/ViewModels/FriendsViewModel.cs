// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SquadDock.Core.Models;
using SquadDock.Core.SquadBridge;
using static SquadDock.Core.ViewModels.BridgeJsonParsing;

namespace SquadDock.Core.ViewModels;

/// <summary>
/// Friends half of the integrated Party &amp; Friends page. Depends only on
/// <see cref="ISquadBridge"/> (nullable: see <see cref="AccountViewModel"/>'s
/// remarks). Parses sb_friends_json/sb_invitations_json defensively: a
/// malformed array or a malformed individual entry is dropped rather than
/// thrown, since the bridge is an external ABI this UI must degrade against.
/// Every action offloads its blocking bridge call to the thread pool and
/// never throws: failures surface as <see cref="StatusMessage"/> text.
/// </summary>
public sealed class FriendsViewModel : ViewModelBase
{
    private readonly ISquadBridge? _bridge;

    private IReadOnlyList<FriendInfo> _friends = Array.Empty<FriendInfo>();
    private IReadOnlyList<InvitationInfo> _invitations = Array.Empty<InvitationInfo>();
    private string _statusMessage;
    private bool _refreshingFriends, _refreshingInvitations;
    public bool IsRefreshingFriends { get => _refreshingFriends; private set => Set(ref _refreshingFriends, value); }
    public bool IsRefreshingInvitations { get => _refreshingInvitations; private set => Set(ref _refreshingInvitations, value); }
    private string _friendsLoadStatus = "Sign in to load friends.";
    private string _invitationLoadStatus = "Sign in to load invitations.";
    public string FriendsLoadStatus { get => _friendsLoadStatus; private set => Set(ref _friendsLoadStatus, value); }
    public string InvitationLoadStatus { get => _invitationLoadStatus; private set => Set(ref _invitationLoadStatus, value); }
    public void Clear() { Friends = Array.Empty<FriendInfo>(); Invitations = Array.Empty<InvitationInfo>(); StatusMessage = "Sign in to load friends."; FriendsLoadStatus = "Sign in to load friends."; InvitationLoadStatus = "Sign in to load invitations."; }

    public FriendsViewModel(ISquadBridge? bridge)
    {
        _bridge = bridge;
        IsBridgeAvailable = bridge is not null;
        _statusMessage = IsBridgeAvailable ? "Sign in to load friends." : "Bridge unavailable: friends are disabled.";
    }

    public bool IsBridgeAvailable { get; }

    public IReadOnlyList<FriendInfo> Friends
    {
        get => _friends;
        private set => Set(ref _friends, value);
    }

    public IReadOnlyList<InvitationInfo> Invitations
    {
        get => _invitations;
        private set => Set(ref _invitations, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => Set(ref _statusMessage, value);
    }

    public async Task RefreshFriendsAsync()
    {
        if (_bridge is null || IsRefreshingFriends) return;
        IsRefreshingFriends = true; FriendsLoadStatus = "Refreshing friends…";
        ISquadBridge bridge = _bridge;
        try
        {
        SquadBridgeJsonResult result = await Task.Run(() => SafeCall(bridge.FriendsJson)).ConfigureAwait(true);
        if (result.Error.IsOk())
        {
            Friends = ParseFriends(result.Json);
            FriendsLoadStatus = $"{Friends.Count} friend(s) loaded.";
            StatusMessage = FriendsLoadStatus;
        }
        else
        {
            FriendsLoadStatus = $"Could not load friends: {result.Error.ToErrorText()}.";
            StatusMessage = FriendsLoadStatus;
        }
        } finally { IsRefreshingFriends = false; }
    }

    public async Task RefreshInvitationsAsync()
    {
        if (_bridge is null || IsRefreshingInvitations) return;
        IsRefreshingInvitations = true; InvitationLoadStatus = "Refreshing invitations…";
        ISquadBridge bridge = _bridge;
        try
        {
        SquadBridgeJsonResult result = await Task.Run(() => SafeCall(bridge.InvitationsJson)).ConfigureAwait(true);
        if (result.Error.IsOk())
        {
            Invitations = ParseInvitations(result.Json);
            InvitationLoadStatus = $"{Invitations.Count} invitation(s) loaded.";
            StatusMessage = InvitationLoadStatus;
        }
        else
        {
            InvitationLoadStatus = $"Could not load invitations: {result.Error.ToErrorText()}.";
            StatusMessage = InvitationLoadStatus;
        }
        } finally { IsRefreshingInvitations = false; }
    }

    /// <summary>Send only the explicitly confirmed friends, once, to the currently verified party.</summary>
    public async Task<bool> InviteFriendsAsync(IReadOnlyCollection<FriendInfo> selected, AccountViewModel account, PartyViewModel party)
    {
        if (_bridge is null) { StatusMessage = "Bridge unavailable: friends are disabled."; return false; }
        if (!account.IsSignedIn || !party.CanInvite || party.PartyId is not string confirmedParty)
        { StatusMessage = "Cannot invite: wait for a confirmed signed-in party ID."; return false; }
        string[] ids = selected.Select(f => f.AccountId).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0 || ids.Any(id => !IsDecimalAccountId(id) || !Friends.Any(f => f.AccountId == id)))
        { StatusMessage = "Select current friends to invite."; return false; }
        ISquadBridge bridge = _bridge;
        SquadBridgeError result = await Task.Run(() => SafeCall(() =>
        {
            // Recheck local status immediately before the existing native call; never
            // send to a different party, stale account, malformed status or unknown ID.
            if (VerifiedInvitePartyId(bridge.StatusJson()) != confirmedParty) return SquadBridgeError.NotInParty;
            return bridge.InviteFriends(string.Join(',', ids));
        }, SquadBridgeError.Internal)).ConfigureAwait(true);
        StatusMessage = result.IsOk() ? $"Invitations sent to {ids.Length} selected friend(s)." : $"Could not send invitations: {result.ToErrorText()}.";
        return result.IsOk();
    }

    public async Task<bool> AcceptInvitationAsync(InvitationInfo invitation)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        if (_bridge is null)
        {
            StatusMessage = "Bridge unavailable: friends are disabled.";
            return false;
        }
        ISquadBridge bridge = _bridge;
        SquadBridgeError error = await Task.Run(() =>
                SafeCall(() => bridge.AcceptInvitation(invitation.Kind, invitation.SessionId), SquadBridgeError.Internal))
            .ConfigureAwait(true);
        StatusMessage = error.IsOk()
            ? $"Accepted invitation from {invitation.Inviter}."
             : $"Could not accept invitation: {error.ToErrorText()}.";
        return error.IsOk();
    }

    private static IReadOnlyList<FriendInfo> ParseFriends(string? json)
    {
        var friends = new List<FriendInfo>();
        using JsonDocument? document = TryParseArray(json);
        if (document is null)
        {
            return friends;
        }
        foreach (JsonElement entry in document.RootElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            if (!TryGetString(entry, "account_id", out string accountId) || accountId.Length == 0)
            {
                continue;
            }
            string onlineId = GetStringOrEmpty(entry, "online_id");
            bool online = GetBoolOrDefault(entry, "online");
            string playing = GetStringOrEmpty(entry, "playing");
            friends.Add(new FriendInfo(accountId, onlineId, online, playing) { AvatarUrl = SafeAvatarUri(GetStringOrEmpty(entry, "avatar_url")) });
        }
        return friends;
    }

    private static IReadOnlyList<InvitationInfo> ParseInvitations(string? json)
    {
        var invitations = new List<InvitationInfo>();
        using JsonDocument? document = TryParseArray(json);
        if (document is null)
        {
            return invitations;
        }
        foreach (JsonElement entry in document.RootElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            if (!TryGetString(entry, "kind", out string kind) || kind.Length == 0)
            {
                continue;
            }
            if (!TryGetString(entry, "session_id", out string sessionId) || sessionId.Length == 0)
            {
                continue;
            }
            invitations.Add(new InvitationInfo(
                kind,
                sessionId,
                GetStringOrEmpty(entry, "inviter"),
                GetStringOrEmpty(entry, "session_name"),
                GetInt64OrDefault(entry, "sent"),
                GetInt32OrDefault(entry, "players"),
                GetInt32OrDefault(entry, "max_players"),
                GetBoolOrDefault(entry, "unread"),
                GetStringOrEmpty(entry, "joining")));
        }
        return invitations;
    }

    private static SquadBridgeJsonResult SafeCall(Func<SquadBridgeJsonResult> call)
    {
        try
        {
            return call();
        }
        catch (Exception)
        {
            return new SquadBridgeJsonResult(null, SquadBridgeError.Internal, null);
        }
    }

    private static T SafeCall<T>(Func<T> call, T fallback)
    {
        try
        {
            return call();
        }
        catch (Exception)
        {
            return fallback;
        }
    }
}
