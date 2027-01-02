// SPDX-License-Identifier: AGPL-3.0-or-later
#if SQUADDOCK_QA_FIXTURE
using SquadDock.Core.SquadBridge;
using SquadDock.Core.Models;
namespace SquadDock.Windows;

// Compilation-only fixture. All values are invented, no native DLL, credentials, network or audio transmission.
internal sealed class QaFixtureBridge : ISquadBridge, IConversationBridge
{
    public bool IsClosed { get; private set; }
    private bool _inParty;
    private bool _signedIn = true;
    private long _session = 1;
    public bool IsMessagingAvailable => !IsClosed;
    public long ConversationSession => _session;
    private int _polls;
    private bool _approval;
    private int _directReads;
    private bool _confirmedSend;
    public bool IsSignedIn() => _signedIn;
    public bool PartyAvailable() => true;
    public SquadBridgeError SignInNpsso(string value) => SquadBridgeError.NotOpen;
    public void SignOut() { _session++; _signedIn = false; _inParty = false; _directReads = 0; _confirmedSend = false; }
    public SquadBridgeError QrSignInStart(string? deviceName = null) { _approval = true; _polls = 0; return SquadBridgeError.Ok; }
    public void QrSignInCancel() { _approval = false; }
    public SquadBridgeJsonResult QrState()
    {
        if (_approval && ++_polls >= 8) { _session++; _signedIn = true; _approval = false; return new("""{"step":"signed_in","active":false}""", SquadBridgeError.Ok, null); }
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
    private static readonly ConversationKey DirectKey = new("qa-direct", "qa-thread-a");
    private static readonly ConversationKey GroupKey = new("qa-group", "qa-thread-b");
    private bool Valid(long session, CancellationToken token) => _signedIn && session == _session && !token.IsCancellationRequested;
    public Task<ConversationResult<IReadOnlyList<PsnConversation>>> ListConversationsAsync(long session, CancellationToken token)
    {
        IReadOnlyList<PsnConversation> items = new PsnConversation[] {
            new(DirectKey, false, "QA direct", new ConversationMember[] { new("7", "QA Alice") }, null, null, false, false),
            new(GroupKey, true, "QA group", new ConversationMember[] { new("7", "QA Alice"), new("8", "QA Ben") }, null, null, false, false)
        };
        return Task.FromResult(Valid(session,token) ? new ConversationResult<IReadOnlyList<PsnConversation>>(items,ConversationError.None) : new(null,ConversationError.SessionChanged));
    }
    public Task<ConversationResult<ConversationPage>> ReadThreadAsync(long session,ConversationKey key,string before,CancellationToken token)
    {
        if (!Valid(session,token) || (key != DirectKey && key != GroupKey)) return Task.FromResult(new ConversationResult<ConversationPage>(null,ConversationError.Invalid));
        if (key == DirectKey && ++_directReads == 2)
            return Task.FromResult(new ConversationResult<ConversationPage>(null,ConversationError.Failed));
        var messages = new List<PsnTextMessage> {new("qa-1",true,key == DirectKey ? "QA received message" : "QA group message","QA Alice","7",false,null)};
        if (key == DirectKey && _confirmedSend) messages.Add(new("qa-2",true,"QA explicit send","QA You","1",true,null));
        if (key == DirectKey && _directReads >= 3) messages.Add(new("qa-3",true,"QA reconnected message","QA Alice","7",false,null));
        var page = new ConversationPage(messages,true);
        return Task.FromResult(new ConversationResult<ConversationPage>(page,ConversationError.None));
    }
    public Task<ConversationResult<PsnTextMessage>> SendTextAsync(long session,ConversationKey key,string text,CancellationToken token)
    {
        if (!Valid(session,token) || key != DirectKey || text != "QA explicit send") return Task.FromResult(new ConversationResult<PsnTextMessage>(null,ConversationError.Failed));
        _confirmedSend = true;
        return Task.FromResult(new ConversationResult<PsnTextMessage>(new("qa-2",true,text,"QA You","1",true,null),ConversationError.None));
    }
    public void Dispose() => IsClosed = true;
}
#endif
