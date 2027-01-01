// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using SquadDock.Core.Models;
using static SquadDock.Core.ViewModels.BridgeJsonParsing;

namespace SquadDock.Core.SquadBridge;

internal static class ConversationJson
{
    private const int MaxPayload = 4_000_000;
    public const int MaxTextLength = 512;
    public const int MaxConversations = 500;
    public const int MaxMessages = 500;

    public static bool ValidId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 512 && !id.Any(char.IsControl);
    public static bool ValidText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length > MaxTextLength || text.Contains('\0')) return false;
        try { _ = new UTF8Encoding(false, true).GetByteCount(text); return true; }
        catch (EncoderFallbackException) { return false; }
    }
    private static DateTimeOffset? Time(JsonElement e, string key)
    {
        if (!e.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out long ms) || ms <= 0) return null;
        try { return DateTimeOffset.FromUnixTimeMilliseconds(ms); } catch (ArgumentOutOfRangeException) { return null; }
    }
    private static PsnTextMessage? Message(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !TryGetString(e, "id", out var id) || !ValidId(id)) return null;
        bool text = GetStringOrEmpty(e, "kind") == "text";
        return new(id, text, text ? GetStringOrEmpty(e,"text") : "", GetStringOrEmpty(e,"sender"),
            GetStringOrEmpty(e,"sender_account_id"), GetBoolOrDefault(e,"from_user"), Time(e,"sent_at_ms"));
    }
    private static JsonDocument? Object(string? json) => json?.Length <= MaxPayload ? TryParseObject(json) : null;
    public static PsnTextMessage? ReadMessage(string json)
    {
        using var doc = Object(json); return doc is null ? null : Message(doc.RootElement);
    }
    public static ConversationPage? Thread(string json)
    {
        using var doc = Object(json);
        if (doc is null || !doc.RootElement.TryGetProperty("messages", out var entries) ||
            entries.ValueKind != JsonValueKind.Array || !IsBool(doc.RootElement,"complete") ||
            entries.GetArrayLength() > MaxMessages) return null;
        return new(entries.EnumerateArray().Select(Message).OfType<PsnTextMessage>()
            .DistinctBy(x => x.Id).ToArray(), GetBoolOrDefault(doc.RootElement,"complete"));
    }
    public static IReadOnlyList<PsnConversation>? Conversations(string json)
    {
        using var doc = json.Length <= MaxPayload ? TryParseArray(json) : null;
        if (doc is null || doc.RootElement.GetArrayLength() > MaxConversations) return null;
        var list = new List<PsnConversation>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var group = GetStringOrEmpty(e,"group_id"); var thread = GetStringOrEmpty(e,"thread_id");
            if (!ValidId(group) || !ValidId(thread) || !IsBool(e,"group") ||
                !e.TryGetProperty("members",out var members) || members.ValueKind != JsonValueKind.Array ||
                members.GetArrayLength() > 100) continue;
            var identity = members.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.Object)
                .Select(x => new ConversationMember(GetStringOrEmpty(x,"account_id"), GetStringOrEmpty(x,"online_id")))
                .Where(x => ValidId(x.AccountId) || !string.IsNullOrWhiteSpace(x.OnlineId)).ToArray();
            list.Add(new(new(group,thread), GetBoolOrDefault(e,"group"), GetStringOrEmpty(e,"name"),identity,
                e.TryGetProperty("latest",out var latest) ? Message(latest) : null,
                Time(e,"updated_at_ms"),GetBoolOrDefault(e,"unread"), GetBoolOrDefault(e,"favorite")));
        }
        return list.DistinctBy(x=>x.Key).ToArray();
    }
}
