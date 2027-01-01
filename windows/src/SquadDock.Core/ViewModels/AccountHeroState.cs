// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using static SquadDock.Core.ViewModels.BridgeJsonParsing;

namespace SquadDock.Core.ViewModels;

/// <summary>Presentation only; never obtains account credentials or contacts PSN.</summary>
public sealed record AccountIdentity(string OnlineId, Uri? AvatarUrl)
{
    public string Initials => OnlineId[..Math.Min(2, OnlineId.Length)].ToUpperInvariant();
    public string Title => $"Signed in as {OnlineId}";
}

public sealed class AccountHeroState
{
    public AccountIdentity? Identity { get; private set; }

    public void Clear() => Identity = null;

    // Identity is verified only by the existing bridge's own participant marker.
    // The pinned signed-in root has no profile fields when no party exists.
    public void Observe(JsonElement status, bool signedIn)
    {
        if (!signedIn) { Clear(); return; }
        if (!status.TryGetProperty("party", out var party) || party.ValueKind != JsonValueKind.Object ||
            GetStringOrEmpty(party, "stage") is not ("joining" or "connecting" or "live" or "leaving") ||
            !party.TryGetProperty("members", out var members) || members.ValueKind != JsonValueKind.Array) return;
        var own = members.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.Object && IsBool(m,"you") && GetBoolOrDefault(m,"you")).ToArray();
        if (own.Length == 0) return; // A confirmed same session may no longer be in a party.
        if (own.Length != 1) { Clear(); return; }
        // A self marker must be on a real participant-shaped record with a
        // decimal account ID. The ID is only validated, never retained/exposed.
        var id = GetStringOrEmpty(own[0], "account_id");
        if (id.Length == 0 || id.Any(c => c < '0' || c > '9') || !ulong.TryParse(id, out ulong numeric) || numeric == 0)
        { Clear(); return; }
        var onlineId = GetStringOrEmpty(own[0], "online_id");
        if (string.IsNullOrWhiteSpace(onlineId) || onlineId.Length > 128 || onlineId.Any(char.IsControl)) { Clear(); return; }
        // Only a provider-supplied, already allowed HTTPS URL may be displayed.
        var avatar = SafeAvatarUri(GetStringOrEmpty(own[0],"avatar_url"));
        Identity = new(onlineId, avatar);
    }
}

/// <summary>Consume one navigation event for an explicit new approval that really signed in.</summary>
public sealed class AccountApprovalNavigation
{
    private bool _armed;
    public void Begin(bool alreadySignedIn) => _armed = !alreadySignedIn;
    public void Cancel() => _armed = false;
    public bool Observe(bool signedIn, QrSignInStep step)
    {
        if (!_armed) return false;
        if (step == QrSignInStep.Failed) { Cancel(); return false; }
        if (!signedIn || step != QrSignInStep.SignedIn) return false;
        Cancel();
        return true;
    }
}
