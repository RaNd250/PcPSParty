// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.SquadBridge;

/// <summary>
/// One JSON result from a bridge call that can fail with a static native
/// error message (sb_friends_json, sb_invitations_json, sb_qr_state_json).
/// </summary>
/// <param name="Json">Heap JSON payload on success; null on failure.</param>
/// <param name="Error">SquadBridgeError.Ok on success.</param>
/// <param name="NativeMessage">Optional static message the bridge supplied on failure.</param>
public readonly record struct SquadBridgeJsonResult(string? Json, SquadBridgeError Error, string? NativeMessage)
{
    /// <summary>
    /// Overrides the record-generated <c>ToString()</c>, which would otherwise
    /// print <see cref="Json"/> in full — this can be a QR sign-in's approval
    /// URL and user code, or a friends/invitations payload: never log or
    /// display the original value. Only its length and the error code survive.
    /// </summary>
    public override string ToString() =>
        $"SquadBridgeJsonResult {{ Json = {(Json is null ? "null" : $"<redacted:{Json.Length} char(s)>")}, "
        + $"Error = {Error}, NativeMessage = {(NativeMessage is null ? "null" : "<redacted>")} }}";
}

/// <summary>
/// Clean managed surface over the native squadbridge C ABI
/// (native/chiaki-party/squadbridge.h). Every call may block on a PSN round
/// trip except where the header says otherwise: callers must not invoke
/// these from a UI thread. The bridge serializes internally, but this
/// interface does not promise call ordering beyond what the native mutex
/// gives: callers should still avoid overlapping calls from multiple
/// threads without reason to.
///
/// No credentials, tokens or party state survive a bridge close or process
/// exit: everything lives in the native process memory only.
/// </summary>
public interface ISquadBridge : IDisposable
{
    /// <summary>True once <see cref="Dispose"/> has run; every call then returns NotOpen.</summary>
    bool IsClosed { get; }

    bool IsSignedIn();

    bool PartyAvailable();

    /// <summary>Signs in with an NPSSO cookie value; held in memory only, never logged.</summary>
    SquadBridgeError SignInNpsso(string npsso);

    void SignOut();

    /// <summary>
    /// Starts QR/code-approval sign-in on a bridge worker thread and returns
    /// at once. Track progress with <see cref="QrState"/>.
    /// </summary>
    SquadBridgeError QrSignInStart(string? deviceName = null);

    /// <summary>Idempotent; does nothing when no QR sign-in is running.</summary>
    void QrSignInCancel();

    SquadBridgeJsonResult QrState();

    /// <summary>party_id is the numeric party id string from the party invite.</summary>
    SquadBridgeError Join(string partyId, bool bridgeOnly);

    SquadBridgeError Leave();

    SquadBridgeError EnableMicrophone();

    SquadBridgeError Mute();

    /// <summary>samples must be exactly 960 int16 values (20 ms at 48 kHz).</summary>
    SquadBridgeError SendMicrophone(ReadOnlySpan<short> samples);

    /// <summary>JSON snapshot of the bridge state; null on failure.</summary>
    string? StatusJson();

    SquadBridgeJsonResult FriendsJson();

    SquadBridgeJsonResult InvitationsJson();

    /// <summary>kind is "game" or "party"; session_id is from <see cref="InvitationsJson"/>.</summary>
    SquadBridgeError AcceptInvitation(string kind, string sessionId);

    SquadBridgeError StartParty(bool bridgeOnly);

    /// <summary>accountIdsCsv is a comma-separated list of decimal account ids.</summary>
    SquadBridgeError InviteFriends(string accountIdsCsv);
}
