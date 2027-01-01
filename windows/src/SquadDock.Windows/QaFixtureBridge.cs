// SPDX-License-Identifier: AGPL-3.0-or-later
#if SQUADDOCK_QA_FIXTURE
using SquadDock.Core.SquadBridge;
namespace SquadDock.Windows;

// Compilation-only fixture. All values are invented, no native DLL, credentials, network or audio transmission.
internal sealed class QaFixtureBridge : ISquadBridge
{
    public bool IsClosed { get; private set; }
    private bool _inParty;
    private bool _signedIn = true;
    private int _polls;
    private bool _approval;
    public bool IsSignedIn() => _signedIn;
    public bool PartyAvailable() => true;
    public SquadBridgeError SignInNpsso(string value) => SquadBridgeError.NotOpen;
    public void SignOut() { _signedIn = false; _inParty = false; }
    public SquadBridgeError QrSignInStart(string? deviceName = null) { _approval = true; _polls = 0; return SquadBridgeError.Ok; }
    public void QrSignInCancel() { _approval = false; }
    public SquadBridgeJsonResult QrState()
    {
        if (_approval && ++_polls >= 8) { _signedIn = true; _approval = false; return new("""{"step":"signed_in","active":false}""", SquadBridgeError.Ok, null); }
        return new("""{"step":"awaiting_approval","active":true,"user_code":"123456","approval_url":"https://sign-in.sony.com/example"}""", SquadBridgeError.Ok, null);
    }
    public SquadBridgeError Join(string partyId, bool bridgeOnly) { _inParty = true; return SquadBridgeError.Ok; }
    public SquadBridgeError Leave() { _inParty = false; return SquadBridgeError.Ok; }
    public SquadBridgeError EnableMicrophone() => SquadBridgeError.MicDisabled;
    public SquadBridgeError Mute() => SquadBridgeError.Ok;
    public SquadBridgeError SendMicrophone(ReadOnlySpan<short> samples) => SquadBridgeError.MicDisabled;
    // Exact legacy missing outer close, to exercise real UI state recovery.
    public string? StatusJson() => !_signedIn ? """{"signed_in":false,"microphone_enabled":false,"party":null}""" : !_inParty ? """{"signed_in":true,"microphone_enabled":false,"identity":{"online_id":"QA You","avatar_url":"https://image.playstation.com/squadock-fixture.png"},"party":null}""" : """{"signed_in":true,"microphone_enabled":false,"party":{"stage":"live","party_id":"123456","microphone_muted":true,"problem":null,"members":[{"account_id":"1","online_id":"QA You","you":true,"talking":false,"muted":true},{"account_id":"7","online_id":"QA Alice","you":false,"talking":true,"muted":false}]}""";
    public SquadBridgeJsonResult FriendsJson() => new("""[{"account_id":"7","online_id":"QA Alice","online":true,"playing":"","avatar_url":"https://image.playstation.com/squadock-fixture.png"},{"account_id":"8","online_id":"QA Ben","online":false,"playing":"","avatar_url":""},{"account_id":"9","online_id":"QA Casey","online":true,"playing":"","avatar_url":""},{"account_id":"10","online_id":"QA Dana","online":true,"playing":"","avatar_url":""}]""", SquadBridgeError.Ok, null);
    public SquadBridgeJsonResult InvitationsJson() => new("[]", SquadBridgeError.Ok, null);
    public SquadBridgeError AcceptInvitation(string kind, string sessionId) => SquadBridgeError.NotOpen;
    public SquadBridgeError StartParty(bool bridgeOnly) { _inParty = true; return SquadBridgeError.Ok; }
    public SquadBridgeError InviteFriends(string accountIdsCsv) => accountIdsCsv is "7,8" or "8,7" or "7" ? SquadBridgeError.Ok : SquadBridgeError.InvalidArg;
    public void Dispose() => IsClosed = true;
}
#endif
