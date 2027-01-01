// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Models;

/// <summary>
/// One member of the active party visit, parsed from the bridge's
/// sb_status_json "party.members[]" entries (see
/// native/chiaki-party/squadbridge.h and pcpsparty/presentation.py's
/// format_status, which renders these same fields).
/// </summary>
/// <param name="AccountId">Decimal PSN account id.</param>
/// <param name="OnlineId">PSN online ID (display name).</param>
/// <param name="IsYou">True for the signed-in account's own entry.</param>
/// <param name="IsMuted">True when this member's microphone is muted.</param>
public sealed record PartyMemberInfo(string AccountId, string OnlineId, bool IsYou, bool IsMuted)
{
    /// <summary>Single-property display text for a WinUI ListView's DisplayMemberPath.</summary>
    public bool IsTalking { get; init; }
    public string ActivityLabel => IsMuted ? "" : IsTalking ? "Speaking" : "Not speaking";
    // Provider-reported self-mute status, never a claim of per-peer local mute.
    public string MicStateLabel => IsMuted ? "Mic muted (reported)" : "Mic on (reported)";
    public string MicGlyph => IsMuted ? "\uF781" : "\uE720";
    public Uri? AvatarUrl { get; init; }
    public string Initials => string.IsNullOrWhiteSpace(OnlineId) ? "?" : OnlineId[..Math.Min(2, OnlineId.Length)].ToUpperInvariant();
    public string Summary => $"{OnlineId}{(IsYou ? " (you)" : string.Empty)}{(IsMuted ? " — muted" : string.Empty)}";
}
