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
    public void Clear() { Friends = Array.Empty<FriendInfo>(); Invitations = Array.Empty<InvitationInfo>(); StatusMessage = "Sign in to load friends."; }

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
        if (_bridge is null)
        {
            return;
        }
        ISquadBridge bridge = _bridge;
        SquadBridgeJsonResult result = await Task.Run(() => SafeCall(bridge.FriendsJson)).ConfigureAwait(true);
        if (result.Error.IsOk())
        {
            Friends = ParseFriends(result.Json);
            StatusMessage = $"{Friends.Count} friend(s) loaded.";
        }
        else
        {
            StatusMessage = $"Could not load friends: {result.Error.ToErrorText()}.";
        }
    }

    public async Task RefreshInvitationsAsync()
    {
        if (_bridge is null)
        {
            return;
        }
        ISquadBridge bridge = _bridge;
        SquadBridgeJsonResult result = await Task.Run(() => SafeCall(bridge.InvitationsJson)).ConfigureAwait(true);
        if (result.Error.IsOk())
        {
            Invitations = ParseInvitations(result.Json);
            StatusMessage = $"{Invitations.Count} invitation(s) loaded.";
        }
        else
        {
            StatusMessage = $"Could not load invitations: {result.Error.ToErrorText()}.";
        }
    }

    public async Task InviteFriendAsync(FriendInfo friend)
    {
        ArgumentNullException.ThrowIfNull(friend);
        if (_bridge is null)
        {
            StatusMessage = "Bridge unavailable: friends are disabled.";
            return;
        }
        ISquadBridge bridge = _bridge;
        SquadBridgeError error = await Task.Run(() => SafeCall(() => bridge.InviteFriends(friend.AccountId), SquadBridgeError.Internal))
            .ConfigureAwait(true);
        StatusMessage = error.IsOk()
            ? $"Invited {friend.OnlineId}."
            : $"Could not invite {friend.OnlineId}: {error.ToErrorText()}.";
    }

    public async Task AcceptInvitationAsync(InvitationInfo invitation)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        if (_bridge is null)
        {
            StatusMessage = "Bridge unavailable: friends are disabled.";
            return;
        }
        ISquadBridge bridge = _bridge;
        SquadBridgeError error = await Task.Run(() =>
                SafeCall(() => bridge.AcceptInvitation(invitation.Kind, invitation.SessionId), SquadBridgeError.Internal))
            .ConfigureAwait(true);
        StatusMessage = error.IsOk()
            ? $"Accepted invitation from {invitation.Inviter}."
            : $"Could not accept invitation: {error.ToErrorText()}.";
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
