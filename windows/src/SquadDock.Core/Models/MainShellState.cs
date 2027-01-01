// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Models;

/// <summary>
/// Immutable snapshot of everything the WinUI shell needs to render its 4
/// tabs. Produced from the bridge's sb_status_json plus sb_friends_json/
/// sb_invitations_json snapshots; Milestone 1's MainWindow renders a single
/// offline <see cref="Initial"/> instance (see docs/csharp-port.md, section
/// "Feature-parity checklist" for what becomes live in later milestones).
///
/// This intentionally stays a plain immutable record rather than a Redux-
/// style reducer: unlike the Xbox prototype (xbox/src/SquadDock.Core/Reducer.cs),
/// which drives a 4-item offline fixture UI from keyboard/gamepad actions,
/// this shell's state changes are driven by asynchronous bridge status/
/// friends/invitations snapshots, not by discrete input actions — a future
/// milestone may still introduce an explicit reducer once real bridge wiring
/// lands, but Milestone 1 has nothing yet to reduce.
/// </summary>
/// <param name="SelectedTab">Which of the 4 tabs is active.</param>
/// <param name="IsBridgeAvailable">True once a native squadbridge handle opened successfully.</param>
/// <param name="IsSignedIn">True once sb_is_signed_in reports a PSN account.</param>
/// <param name="PartyAvailable">True when sb_party_available allows party voice in this build.</param>
/// <param name="PartyMembers">Members of the active party visit, empty when not in a party.</param>
/// <param name="Friends">The signed-in account's PSN friends list.</param>
/// <param name="Conversation">Always empty in Milestone 1; see <see cref="ConversationMessage"/>.</param>
/// <param name="MicDevices">Enumerated capture devices for the Voice &amp; Devices tab.</param>
/// <param name="SpeakerDevices">Enumerated render devices for the Voice &amp; Devices tab.</param>
/// <param name="StatusMessage">One-line human status, mirroring pcpsparty/presentation.py's format_status.</param>
public sealed record MainShellState(
    AppTab SelectedTab,
    bool IsBridgeAvailable,
    bool IsSignedIn,
    bool PartyAvailable,
    IReadOnlyList<PartyMemberInfo> PartyMembers,
    IReadOnlyList<FriendInfo> Friends,
    IReadOnlyList<ConversationMessage> Conversation,
    IReadOnlyList<AudioDeviceInfo> MicDevices,
    IReadOnlyList<AudioDeviceInfo> SpeakerDevices,
    string StatusMessage)
{
    /// <summary>The offline, not-yet-connected state Milestone 1's shell starts in.</summary>
    public static MainShellState Initial { get; } = new(
        SelectedTab: AppTab.Party,
        IsBridgeAvailable: false,
        IsSignedIn: false,
        PartyAvailable: false,
        PartyMembers: Array.Empty<PartyMemberInfo>(),
        Friends: Array.Empty<FriendInfo>(),
        Conversation: Array.Empty<ConversationMessage>(),
        MicDevices: new[] { new AudioDeviceInfo(-1, "System default", IsDefault: true) },
        SpeakerDevices: new[] { new AudioDeviceInfo(-1, "System default", IsDefault: true) },
        StatusMessage: "no bridge");
}
