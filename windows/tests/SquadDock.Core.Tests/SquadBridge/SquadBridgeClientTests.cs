// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.SquadBridge;
using Xunit;

namespace SquadDock.Core.Tests.SquadBridge;

public class SquadBridgeClientTests
{
    [Fact]
    public void TryOpen_Success_ReturnsAnOpenClient()
    {
        var fake = new FakeSquadBridgeNativeApi();
        (SquadBridgeClient? client, string? error) = SquadBridgeClient.TryOpen(null, null, fake);
        Assert.NotNull(client);
        Assert.Null(error);
        Assert.False(client!.IsClosed);
        client.Dispose();
    }

    [Fact]
    public void TryOpen_Failure_ReturnsNativeMessageAndNoClient()
    {
        var fake = new FakeSquadBridgeNativeApi { OpenShouldFail = true, OpenErrorMessage = "no http provider" };
        (SquadBridgeClient? client, string? error) = SquadBridgeClient.TryOpen(null, null, fake);
        Assert.Null(client);
        Assert.Equal("no http provider", error);
    }

    [Fact]
    public void TryOpen_Failure_WithoutNativeMessage_FallsBackToGenericReason()
    {
        var fake = new FakeSquadBridgeNativeApi { OpenShouldFail = true, OpenErrorMessage = null };
        (SquadBridgeClient? client, string? error) = SquadBridgeClient.TryOpen(null, null, fake);
        Assert.Null(client);
        Assert.Equal("bridge refused to open", error);
    }

    [Fact]
    public void Dispose_IsIdempotent_AndClosesTheNativeHandleExactlyOnce()
    {
        var fake = new FakeSquadBridgeNativeApi();
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);
        client!.Dispose();
        client.Dispose();
        Assert.Equal(1, fake.CloseCallCount);
        Assert.True(client.IsClosed);
    }

    [Fact]
    public void CallsAfterDispose_ReturnNotOpen_AndNeverReachTheNative()
    {
        var fake = new FakeSquadBridgeNativeApi();
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);
        client!.Dispose();

        Assert.Equal(SquadBridgeError.NotOpen, client.SignInNpsso("npsso"));
        Assert.Equal(SquadBridgeError.NotOpen, client.Join("123", true));
        Assert.Equal(SquadBridgeError.NotOpen, client.Leave());
        Assert.Null(client.StatusJson());
        Assert.False(client.IsSignedIn());
    }

    [Fact]
    public void SignInNpsso_EmptyValue_IsRejectedLocallyWithoutCallingNative()
    {
        var fake = new FakeSquadBridgeNativeApi();
        int calls = 0;
        fake.SignInNpssoImpl = (_, _) =>
        {
            calls++;
            return 0;
        };
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);
        Assert.Equal(SquadBridgeError.InvalidArg, client!.SignInNpsso(""));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void SignInNpsso_MapsNativeErrorCode()
    {
        var fake = new FakeSquadBridgeNativeApi { SignInNpssoImpl = (_, _) => -6 };
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);
        Assert.Equal(SquadBridgeError.SignInFailed, client!.SignInNpsso("some-npsso"));
    }

    [Fact]
    public void QrSignInStart_And_Cancel_DelegateToNative()
    {
        var fake = new FakeSquadBridgeNativeApi { QrSignInStartImpl = (_, name) => name == "SquadDock" ? 0 : -3 };
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);
        Assert.Equal(SquadBridgeError.Ok, client!.QrSignInStart("SquadDock"));
        Assert.Equal(SquadBridgeError.InvalidArg, client.QrSignInStart("bad"));
        client.QrSignInCancel();
    }

    [Fact]
    public void FriendsJson_Success_ReturnsDecodedJsonAndFreesExactlyTheJsonBuffer()
    {
        var fake = new FakeSquadBridgeNativeApi { FriendsJsonImpl = () => ("[{\"online_id\":\"alice\"}]", 0, null) };
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);
        SquadBridgeJsonResult result = client!.FriendsJson();
        Assert.Equal(SquadBridgeError.Ok, result.Error);
        Assert.Equal("[{\"online_id\":\"alice\"}]", result.Json);
        Assert.Equal(1, fake.FreeStringCallCount);
    }

    [Fact]
    public void FriendsJson_Failure_ReturnsTheStaticNativeMessageAndFreesNothing()
    {
        var fake = new FakeSquadBridgeNativeApi { FriendsJsonImpl = () => (null, -13, "PSN did not answer") };
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);
        SquadBridgeJsonResult result = client!.FriendsJson();
        Assert.Equal(SquadBridgeError.PsnFailed, result.Error);
        Assert.Null(result.Json);
        Assert.Equal("PSN did not answer", result.NativeMessage);
        Assert.Equal(0, fake.FreeStringCallCount);
    }

    [Fact]
    public void InvitationsJson_And_QrState_RoundTripJson()
    {
        var fake = new FakeSquadBridgeNativeApi
        {
            InvitationsJsonImpl = () => ("[]", 0, null),
            QrStateJsonImpl = () => ("{\"active\":true,\"step\":\"awaiting_approval\"}", 0, null),
        };
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);
        Assert.Equal("[]", client!.InvitationsJson().Json);
        Assert.Equal("{\"active\":true,\"step\":\"awaiting_approval\"}", client.QrState().Json);
    }

    [Fact]
    public void StatusJson_DecodesAndFreesTheNativeBuffer()
    {
        var fake = new FakeSquadBridgeNativeApi { StatusJsonImpl = () => "{\"signed_in\":true}" };
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);
        Assert.Equal("{\"signed_in\":true}", client!.StatusJson());
        Assert.Equal(1, fake.FreeStringCallCount);
    }

    [Fact]
    public void StatusJson_NullFromNative_ReturnsNullWithoutFreeing()
    {
        var fake = new FakeSquadBridgeNativeApi { StatusJsonImpl = () => null };
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);
        Assert.Null(client!.StatusJson());
        Assert.Equal(0, fake.FreeStringCallCount);
    }

    [Fact]
    public void SendMicrophone_WrongFrameSize_IsRejectedLocally()
    {
        var fake = new FakeSquadBridgeNativeApi();
        bool called = false;
        fake.SendMicrophoneImpl = (_, _, _) =>
        {
            called = true;
            return 0;
        };
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);
        Assert.Equal(SquadBridgeError.InvalidArg, client!.SendMicrophone(new short[100]));
        Assert.False(called);
    }

    [Fact]
    public void SendMicrophone_ExactFrameSize_ReachesNativeWithTheSameSamples()
    {
        short[] captured = Array.Empty<short>();
        var fake = new FakeSquadBridgeNativeApi
        {
            SendMicrophoneImpl = (_, samples, _) =>
            {
                captured = samples;
                return 0;
            },
        };
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);
        short[] frame = new short[960];
        frame[0] = 1234;
        Assert.Equal(SquadBridgeError.Ok, client!.SendMicrophone(frame));
        Assert.Equal(960, captured.Length);
        Assert.Equal(1234, captured[0]);
    }

    [Fact]
    public void StatusCallback_DeliversDecodedJsonOnTheManagedSide()
    {
        var fake = new FakeSquadBridgeNativeApi();
        string? received = null;
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(json => received = json, null, fake);
        fake.RaiseStatus("{\"signed_in\":false}");
        Assert.Equal("{\"signed_in\":false}", received);
        client!.Dispose();
    }

    [Fact]
    public void PlaybackCallback_CopiesPcmSamplesBeforeReturning()
    {
        var fake = new FakeSquadBridgeNativeApi();
        short[]? received = null;
        (SquadBridgeClient? client, _) =
            SquadBridgeClient.TryOpen(null, samples => received = samples.ToArray(), fake);
        fake.RaisePlayback(new short[] { 1, 2, 3, -4 });
        Assert.Equal(new short[] { 1, 2, 3, -4 }, received);
        client!.Dispose();
    }

    [Fact]
    public void JoinLeaveStartPartyInviteAcceptMute_MapNativeErrorCodes()
    {
        var fake = new FakeSquadBridgeNativeApi
        {
            JoinImpl = (_, id, bridgeOnly) => id == "555" && bridgeOnly == 1 ? 0 : -8,
            LeaveImpl = _ => -10,
            StartPartyImpl = (_, _) => -11,
            InviteFriendsImpl = (_, csv) => csv == "1,2,3" ? 0 : -3,
            AcceptInvitationImpl = (_, kind, _) => kind == "party" ? 0 : -9,
            MuteImpl = _ => -12,
            EnableMicrophoneImpl = _ => 0,
        };
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);

        Assert.Equal(SquadBridgeError.Ok, client!.Join("555", true));
        Assert.Equal(SquadBridgeError.InvalidParty, client.Join("000", true));
        Assert.Equal(SquadBridgeError.NotInParty, client.Leave());
        Assert.Equal(SquadBridgeError.AlreadyInParty, client.StartParty(true));
        Assert.Equal(SquadBridgeError.Ok, client.InviteFriends("1,2,3"));
        Assert.Equal(SquadBridgeError.InvalidArg, client.InviteFriends("bad"));
        Assert.Equal(SquadBridgeError.Ok, client.AcceptInvitation("party", "abc"));
        Assert.Equal(SquadBridgeError.JoinRefused, client.AcceptInvitation("game", "abc"));
        Assert.Equal(SquadBridgeError.MicDisabled, client.Mute());
        Assert.Equal(SquadBridgeError.Ok, client.EnableMicrophone());
    }

    [Fact]
    public void Join_EmptyPartyId_IsRejectedLocally()
    {
        var fake = new FakeSquadBridgeNativeApi();
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);
        Assert.Equal(SquadBridgeError.InvalidParty, client!.Join("", true));
    }

    [Fact]
    public void AcceptInvitation_MissingArgs_IsRejectedLocally()
    {
        var fake = new FakeSquadBridgeNativeApi();
        (SquadBridgeClient? client, _) = SquadBridgeClient.TryOpen(null, null, fake);
        Assert.Equal(SquadBridgeError.InvalidArg, client!.AcceptInvitation("", "abc"));
        Assert.Equal(SquadBridgeError.InvalidArg, client.AcceptInvitation("party", ""));
    }

    [Theory]
    [InlineData(typeof(DllNotFoundException))]
    [InlineData(typeof(EntryPointNotFoundException))]
    [InlineData(typeof(BadImageFormatException))]
    public void TryOpen_NativeLoadException_ReturnsNullClientAndNonEmptyReason_InsteadOfThrowing(Type exceptionType)
    {
        var fake = new FakeSquadBridgeNativeApi { OpenThrows = (Exception)Activator.CreateInstance(exceptionType)! };

        (SquadBridgeClient? client, string? error) =
            SquadBridgeClient.TryOpen(_ => { }, _ => { }, fake);

        Assert.Null(client);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void TryOpen_UnexpectedException_StillPropagates()
    {
        var fake = new FakeSquadBridgeNativeApi { OpenThrows = new InvalidOperationException("unexpected") };

        Assert.Throws<InvalidOperationException>(() => SquadBridgeClient.TryOpen(null, null, fake));
    }

    [Fact]
    public void StatusCallback_ThrowingSubscriber_IsContainedAndNeverPropagates()
    {
        var fake = new FakeSquadBridgeNativeApi();
        (SquadBridgeClient? client, _) =
            SquadBridgeClient.TryOpen(_ => throw new InvalidOperationException("boom"), null, fake);

        Exception? thrown = Record.Exception(() => fake.RaiseStatus("{\"signed_in\":false}"));

        Assert.Null(thrown);
        client!.Dispose();
    }

    [Fact]
    public void PlaybackCallback_ThrowingSubscriber_IsContainedAndNeverPropagates()
    {
        var fake = new FakeSquadBridgeNativeApi();
        (SquadBridgeClient? client, _) =
            SquadBridgeClient.TryOpen(null, _ => throw new InvalidOperationException("boom"), fake);

        Exception? thrown = Record.Exception(() => fake.RaisePlayback(new short[] { 1, 2, 3 }));

        Assert.Null(thrown);
        client!.Dispose();
    }
}
