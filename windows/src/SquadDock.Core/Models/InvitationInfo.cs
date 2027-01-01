// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Models;

/// <summary>
/// One incoming PSN invitation, parsed from sb_invitations_json
/// (native/chiaki-party/squadbridge.h):
/// <c>[{"kind":"game"|"party","session_id":"...","inviter":"...",
/// "session_name":"...","sent":&lt;epoch ms&gt;,"players":&lt;n&gt;,
/// "max_players":&lt;n&gt;,"unread":true|false,
/// "joining":"joinable"|"already_joined"|"full"|"cannot_join"}]</c>.
/// Invitation data is personal information: held in memory only, never
/// logged or persisted.
/// </summary>
/// <param name="Kind">"game" or "party"; passed back to AcceptInvitation verbatim.</param>
/// <param name="SessionId">Passed back to AcceptInvitation verbatim.</param>
/// <param name="Inviter">PSN online ID of the inviter, or empty.</param>
/// <param name="SessionName">Display name of the session, or empty.</param>
/// <param name="SentAtUnixMilliseconds">When PSN recorded the invitation.</param>
/// <param name="Players">Current player count.</param>
/// <param name="MaxPlayers">Maximum player count, 0 when unknown.</param>
/// <param name="Unread">True when not yet seen.</param>
/// <param name="Joining">One of "joinable", "already_joined", "full", "cannot_join".</param>
public sealed record InvitationInfo(
    string Kind,
    string SessionId,
    string Inviter,
    string SessionName,
    long SentAtUnixMilliseconds,
    int Players,
    int MaxPlayers,
    bool Unread,
    string Joining)
{
    /// <summary>Single-property display text for a WinUI ListView's DisplayMemberPath.</summary>
    public string Summary =>
        $"{(string.IsNullOrEmpty(Inviter) ? "Unknown" : Inviter)} — " +
        $"{(string.IsNullOrEmpty(SessionName) ? Kind : SessionName)} ({Joining})";
}
