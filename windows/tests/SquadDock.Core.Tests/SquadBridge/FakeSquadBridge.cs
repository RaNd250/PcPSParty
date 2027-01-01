// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.SquadBridge;

namespace SquadDock.Core.Tests.SquadBridge;

/// <summary>
/// In-memory stand-in for <see cref="ISquadBridge"/> itself (as opposed to
/// <see cref="FakeSquadBridgeNativeApi"/>, which stands in for the native DLL
/// underneath <see cref="SquadBridgeClient"/>): the view models under
/// SquadDock.Core.ViewModels depend on the managed <see cref="ISquadBridge"/>
/// surface directly, so their tests fake that surface rather than going
/// through P/Invoke marshaling a second time.
/// </summary>
internal sealed class FakeSquadBridge : ISquadBridge
{
    public bool IsClosed { get; private set; }

    public bool SignedIn;
    public bool PartyIsAvailable = true;
    public string? Status = "{\"signed_in\":false,\"microphone_enabled\":false,\"party\":null}";
    public SquadBridgeJsonResult Friends = new("[]", SquadBridgeError.Ok, null);
    public SquadBridgeJsonResult Invitations = new("[]", SquadBridgeError.Ok, null);

    public SquadBridgeError JoinResult = SquadBridgeError.Ok;
    public SquadBridgeError LeaveResult = SquadBridgeError.Ok;
    public SquadBridgeError EnableMicrophoneResult = SquadBridgeError.Ok;
    public SquadBridgeError MuteResult = SquadBridgeError.Ok;
    public SquadBridgeError AcceptInvitationResult = SquadBridgeError.Ok;
    public SquadBridgeError InviteFriendsResult = SquadBridgeError.Ok;
    public SquadBridgeError StartPartyResult = SquadBridgeError.Ok;

    public int SignOutCallCount;
    public int FramesSent;
    public int LastFrameSize;
    public SquadBridgeError SendResult = SquadBridgeError.Ok;
    public int StartPartyCount;
    public int InviteCallCount;
    public string? StatusAfterCreate;
    public int QrStartCallCount;
    public int QrCancelCallCount;
    public SquadBridgeError QrStartResult = SquadBridgeError.Ok;
    public SquadBridgeJsonResult QrResult = new("{\"active\":true,\"step\":\"preparing\"}", SquadBridgeError.Ok, null);
    public string? LastJoinedPartyId;
    public bool? LastJoinBridgeOnly;
    public string? LastInvitedAccountIdsCsv;
    public (string Kind, string SessionId)? LastAcceptedInvitation;

    public bool IsSignedIn() => SignedIn;

    public bool PartyAvailable() => PartyIsAvailable;

    public SquadBridgeError SignInNpsso(string npsso) => SquadBridgeError.Ok;

    public void SignOut()
    {
        SignOutCallCount++;
        SignedIn = false;
    }

    public SquadBridgeError QrSignInStart(string? deviceName = null) { QrStartCallCount++; return QrStartResult; }

    public void QrSignInCancel() { QrCancelCallCount++; }

    public SquadBridgeJsonResult QrState() => QrResult;

    public SquadBridgeError Join(string partyId, bool bridgeOnly)
    {
        LastJoinedPartyId = partyId;
        LastJoinBridgeOnly = bridgeOnly;
        return JoinResult;
    }

    public SquadBridgeError Leave() => LeaveResult;

    public SquadBridgeError EnableMicrophone() => EnableMicrophoneResult;

    public SquadBridgeError Mute() => MuteResult;

    public SquadBridgeError SendMicrophone(ReadOnlySpan<short> samples) { FramesSent++; LastFrameSize = samples.Length; return SendResult; }

    public string? StatusJson() => Status;

    public SquadBridgeJsonResult FriendsJson() => Friends;

    public SquadBridgeJsonResult InvitationsJson() => Invitations;

    public SquadBridgeError AcceptInvitation(string kind, string sessionId)
    {
        LastAcceptedInvitation = (kind, sessionId);
        return AcceptInvitationResult;
    }

    public SquadBridgeError StartParty(bool bridgeOnly) { StartPartyCount++; if (StatusAfterCreate is not null) Status = StatusAfterCreate; return StartPartyResult; }

    public SquadBridgeError InviteFriends(string accountIdsCsv)
    {
        InviteCallCount++; LastInvitedAccountIdsCsv = accountIdsCsv;
        return InviteFriendsResult;
    }

    public void Dispose() => IsClosed = true;
}
