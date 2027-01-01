// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Models;

/// <summary>Identifiers are opaque PSN conversation identifiers, never voice-party IDs.</summary>
public sealed record ConversationKey(string GroupId, string ThreadId)
{
    public override string ToString() => "ConversationKey { redacted }";
}
public sealed record ConversationMember(string AccountId, string OnlineId)
{
    public override string ToString() => "ConversationMember { redacted }";
}
public sealed record PsnTextMessage(string Id, bool IsText, string Text, string SenderOnlineId,
    string SenderAccountId, bool IsOwnMessage, DateTimeOffset? SentAtUtc)
{
    public string DisplayText => IsText ? Text : "Unsupported message";
    public override string ToString() => "PsnTextMessage { redacted }";
}
public sealed record PsnConversation(ConversationKey Key, bool IsGroup, string Name,
    IReadOnlyList<ConversationMember> Members, PsnTextMessage? Latest, DateTimeOffset? UpdatedAtUtc,
    bool Unread, bool Favorite)
{
    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name :
        string.Join(", ", Members.Select(m => m.OnlineId).Where(s => !string.IsNullOrWhiteSpace(s)).DefaultIfEmpty("Unknown conversation"));
    public override string ToString() => "PsnConversation { redacted }";
}
public sealed record ConversationPage(IReadOnlyList<PsnTextMessage> Messages, bool Complete)
{
    public override string ToString() => "ConversationPage { redacted }";
}
