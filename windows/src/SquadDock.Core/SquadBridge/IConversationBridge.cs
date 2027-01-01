// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Models;

namespace SquadDock.Core.SquadBridge;

public enum ConversationError { None, Unavailable, SessionChanged, Busy, Invalid, Cancelled, Failed }
public sealed record ConversationResult<T>(T? Value, ConversationError Error) where T : class
{
    public bool Success => Error == ConversationError.None && Value is not null;
    public override string ToString() => "ConversationResult { " + Error + " }";
}

/// <summary>Optional messaging surface. An operation is scoped to the current native login generation.</summary>
public interface IConversationBridge
{
    bool IsMessagingAvailable { get; }
    long ConversationSession { get; }
    Task<ConversationResult<IReadOnlyList<PsnConversation>>> ListConversationsAsync(long session, CancellationToken token);
    Task<ConversationResult<ConversationPage>> ReadThreadAsync(long session, ConversationKey key, string before, CancellationToken token);
    Task<ConversationResult<PsnTextMessage>> SendTextAsync(long session, ConversationKey key, string text, CancellationToken token);
}
