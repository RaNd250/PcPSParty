// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Models;

/// <summary>
/// One PSN friend, parsed from sb_friends_json (native/chiaki-party/squadbridge.h):
/// <c>[{"account_id":"...","online_id":"...","online":true,"playing":"..."}]</c>.
/// Friend data is personal information: held in memory only, never logged or persisted.
/// </summary>
/// <param name="AccountId">Decimal PSN account id.</param>
/// <param name="OnlineId">PSN online ID (display name).</param>
/// <param name="Online">True when the friend is currently online.</param>
/// <param name="Playing">Title currently being played, or empty.</param>
public sealed record FriendInfo(string AccountId, string OnlineId, bool Online, string Playing)
{
    /// <summary>Single-property display text for a WinUI ListView's DisplayMemberPath.</summary>
    public Uri? AvatarUrl { get; init; }
    public string Initials => string.IsNullOrWhiteSpace(OnlineId) ? "?" : OnlineId[..Math.Min(2, OnlineId.Length)].ToUpperInvariant();
    public string ContextActionLabel => $"Friend actions for {OnlineId}";
    public string PresenceGlyph => Online ? "●" : "○";
    public string Summary =>
        Online && !string.IsNullOrEmpty(Playing) ? $"{OnlineId} — playing {Playing}" :
        Online ? $"{OnlineId} — online" : $"{OnlineId} — offline";
}
