// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Models;

/// <summary>
/// The 4 tabs of the desktop client, in the exact order pcpsparty/gui.py's
/// PartyWindow builds them (PR #22, feature/responsive-windows-ui-20270101):
/// Party, Conversation, Voice &amp; Devices, Friends.
/// </summary>
public enum AppTab
{
    Party = 0,
    Conversation = 1,
    VoiceAndDevices = 2,
    Friends = 3,
}

/// <summary>Display metadata for one tab, for the WinUI navigation shell.</summary>
/// <param name="Tab">The tab identity.</param>
/// <param name="Title">Exact label text from pcpsparty/gui.py's tab titles.</param>
public readonly record struct AppTabInfo(AppTab Tab, string Title);

public static class AppTabs
{
    /// <summary>
    /// Ordered tab metadata, matching pcpsparty/gui.py:
    /// <c>("Party", "Conversation", "Voice &amp; Devices", "Friends")</c>.
    /// </summary>
    public static readonly IReadOnlyList<AppTabInfo> All = new[]
    {
        new AppTabInfo(AppTab.Party, "Party"),
        new AppTabInfo(AppTab.Conversation, "Conversation"),
        new AppTabInfo(AppTab.VoiceAndDevices, "Voice & Devices"),
        new AppTabInfo(AppTab.Friends, "Friends"),
    };
}
