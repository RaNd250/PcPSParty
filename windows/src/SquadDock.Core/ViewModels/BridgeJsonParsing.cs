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
