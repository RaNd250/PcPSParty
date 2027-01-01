// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Psn;

/// <summary>
/// In-memory OAuth token material for a signed-in PSN account. Never write
/// these to disk, logs, exported diagnostics or repository fixtures (see
/// Storage/ITokenStore for the persistence boundary, which Milestone 1 keeps
/// in-memory-only on purpose).
/// </summary>
/// <param name="AccessToken">Read-only for a future Remote Play relay session, like chiaki-ng.</param>
/// <param name="RefreshToken">May be absent if Sony's response omitted it; the prior value is then kept.</param>
/// <param name="ExpiresAtUnixSeconds">Absolute expiry, computed from the response's expires_in at exchange time.</param>
/// <param name="AccountId">chiaki-ng account ID: base64 of the 8 little-endian user_id bytes.</param>
public sealed record PsnTokens(
    string AccessToken,
    string? RefreshToken,
    long ExpiresAtUnixSeconds,
    string? AccountId)
{
    public bool IsExpired(DateTimeOffset now) => now.ToUnixTimeSeconds() >= ExpiresAtUnixSeconds;

    /// <summary>
    /// Overrides the record-generated <c>ToString()</c>, which would otherwise
    /// print <see cref="AccessToken"/>, <see cref="RefreshToken"/> and
    /// <see cref="AccountId"/> in full: never log or display this value's
    /// tokens or account identifier.
    /// </summary>
    public override string ToString() =>
        $"PsnTokens {{ AccessToken = <redacted>, RefreshToken = {(RefreshToken is null ? "<none>" : "<redacted>")}, "
        + $"ExpiresAtUnixSeconds = {ExpiresAtUnixSeconds}, "
        + $"AccountId = {(AccountId is null ? "<none>" : "<redacted>")} }}";
}
