// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Models;

/// <summary>
/// Shape for a future Conversation tab message. The native squadbridge has
/// no text-chat API today (see native/chiaki-party/squadbridge.h and
/// pcpsparty/gui.py's Conversation tab, which shows "Party text chat" /
/// "Direct messages" as explicitly unavailable). This model exists so the
/// WinUI shell's Conversation tab and any future bridge-backed
/// implementation share one shape; Milestone 1 never constructs a real
/// instance of this type.
/// </summary>
/// <param name="SenderOnlineId">PSN online ID of the sender.</param>
/// <param name="Text">Message body.</param>
/// <param name="SentAtUtc">When the message was sent.</param>
/// <param name="IsOwnMessage">True when the signed-in account sent it.</param>
public sealed record ConversationMessage(string SenderOnlineId, string Text, DateTimeOffset SentAtUtc, bool IsOwnMessage);
