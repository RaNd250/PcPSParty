// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;

namespace SquadDock.Core.ViewModels;

/// <summary>
/// Defensive field readers shared by the bridge-backed view models when
/// parsing sb_status_json/sb_friends_json/sb_invitations_json
/// (native/chiaki-party/squadbridge.h): every value is optional and
/// best-effort, never throwing on a missing or wrong-typed field, since the
/// bridge is an external, evolving ABI the UI must degrade gracefully
/// against rather than crash on.
/// </summary>
internal static class BridgeJsonParsing
{
    public static Uri? SafeAvatarUri(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)) return null;
        string host = uri.IdnHost.ToLowerInvariant();
        return new[] { "playstation.com", "playstation.net", "sony.com", "sonyentertainmentnetwork.com" }
            .Any(domain => host == domain || host.EndsWith("." + domain, StringComparison.Ordinal)) ? uri : null;
    }

    public static bool TryGetString(JsonElement obj, string name, out string value)
    {
        if (obj.TryGetProperty(name, out JsonElement element) && element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString() ?? string.Empty;
            return true;
        }
        value = string.Empty;
        return false;
    }

    public static string GetStringOrEmpty(JsonElement obj, string name) =>
        TryGetString(obj, name, out string value) ? value : string.Empty;

    public static bool GetBoolOrDefault(JsonElement obj, string name, bool defaultValue = false) =>
        obj.TryGetProperty(name, out JsonElement element) && element.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? element.GetBoolean()
            : defaultValue;

    public static int GetInt32OrDefault(JsonElement obj, string name, int defaultValue = 0) =>
        obj.TryGetProperty(name, out JsonElement element)
        && element.ValueKind == JsonValueKind.Number
        && element.TryGetInt32(out int value)
            ? value
            : defaultValue;

    public static long GetInt64OrDefault(JsonElement obj, string name, long defaultValue = 0) =>
        obj.TryGetProperty(name, out JsonElement element)
        && element.ValueKind == JsonValueKind.Number
        && element.TryGetInt64(out long value)
            ? value
            : defaultValue;

    /// <summary>
    /// Compatibility with the exact installed native serializer (pinned tree ce1b09df):
    /// the non-null party branch emits one closing brace too few. Never repair arbitrary
    /// truncated JSON, and never reconstruct fields or infer sign-in. Accept the single
    /// missing outer brace only for the precise compact native status shape.
    /// </summary>
    public static JsonDocument? TryParseBridgeStatus(string? json)
    {
        JsonDocument? document = TryParseObject(json);
        if (document is not null) return document;
        if (json is null || json.Length > 1_000_000 ||
            !json.StartsWith("{\"signed_in\":", StringComparison.Ordinal) ||
            !json.EndsWith("]}", StringComparison.Ordinal)) return null;
        document = TryParseObject(json + "}");
        if (document is null) return null;
        JsonElement root = document.RootElement;
        bool valid = ExactKeys(root, "signed_in", "microphone_enabled", "party") &&
            IsBool(root, "signed_in") && IsBool(root, "microphone_enabled") &&
            root.TryGetProperty("party", out JsonElement party) && party.ValueKind == JsonValueKind.Object &&
            ExactKeys(party, "stage", "party_id", "microphone_muted", "problem", "members") &&
            GetStringOrEmpty(party, "stage") is ("joining" or "connecting" or "live" or "leaving" or "left" or "failed") &&
            TryGetString(party, "party_id", out _) && IsBool(party, "microphone_muted") &&
            party.TryGetProperty("problem", out JsonElement problem) && problem.ValueKind is (JsonValueKind.String or JsonValueKind.Null) &&
            party.TryGetProperty("members", out JsonElement members) && members.ValueKind == JsonValueKind.Array &&
            members.EnumerateArray().All(member => member.ValueKind == JsonValueKind.Object &&
                ExactKeys(member, "account_id", "online_id", "you", "talking", "muted") &&
                TryGetString(member, "account_id", out string id) && IsDecimalAccountId(id) &&
                TryGetString(member, "online_id", out _) && IsBool(member, "you") && IsBool(member, "talking") && IsBool(member, "muted"));
        if (valid) return document;
        document.Dispose(); return null;
    }

    private static bool ExactKeys(JsonElement element, params string[] keys) =>
        element.ValueKind == JsonValueKind.Object && element.EnumerateObject().Select(x => x.Name).SequenceEqual(keys);
    internal static bool IsBool(JsonElement element, string key) =>
        element.TryGetProperty(key, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False;
    public static bool IsDecimalAccountId(string id) => id.Length > 0 && id.All(c => c >= '0' && c <= '9') && ulong.TryParse(id, out _);
    public static bool IsActivePartyStage(string stage) => stage is "joining" or "connecting" or "live";
    public static string? VerifiedInvitePartyId(string? status)
    {
        using JsonDocument? document = TryParseBridgeStatus(status);
        if (document is null || !IsBool(document.RootElement, "signed_in") ||
            !GetBoolOrDefault(document.RootElement, "signed_in") || !IsBool(document.RootElement, "microphone_enabled") ||
            !document.RootElement.TryGetProperty("party", out JsonElement party) || party.ValueKind != JsonValueKind.Object ||
            !IsActivePartyStage(GetStringOrEmpty(party, "stage")) || !IsBool(party, "microphone_muted") ||
            !party.TryGetProperty("members", out JsonElement members) || members.ValueKind != JsonValueKind.Array) return null;
        string id = GetStringOrEmpty(party, "party_id");
        return string.IsNullOrWhiteSpace(id) ? null : id;
    }

    /// <summary>Parses a JSON document whose root must be an object; returns null on any malformed input.</summary>
    public static JsonDocument? TryParseObject(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }
        try
        {
            JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                document.Dispose();
                return null;
            }
            return document;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Parses a JSON document whose root must be an array; returns null on any malformed input.</summary>
    public static JsonDocument? TryParseArray(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }
        try
        {
            JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                document.Dispose();
                return null;
            }
            return document;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
