// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.InteropServices;
using SquadDock.Core.SquadBridge;

namespace SquadDock.Core.Tests.SquadBridge;

/// <summary>
/// In-memory stand-in for the native squadbridge DLL. Allocates real
/// unmanaged UTF-8 buffers (CoTaskMem) for every char*/char** result, so
/// SquadBridgeClient's Marshal.PtrToStringUTF8 + sb_free_string round trip,
/// error mapping and callback delivery are exercised exactly as they would
/// be against the real library, without ever loading it.
/// </summary>
internal sealed class FakeSquadBridgeNativeApi : ISquadBridgeNativeApi
{
    public static readonly IntPtr FakeHandle = new(0x5A11);

    public bool OpenShouldFail;
    public string? OpenErrorMessage = "fake bridge refused to open";
    public Exception? OpenThrows;
    public int CloseCallCount;
    public int FreeStringCallCount;
    private readonly HashSet<IntPtr> _liveAllocations = new();

    public SquadBridgeNative.SbStatusFn? StatusCallback { get; private set; }
    public SquadBridgeNative.SbPlaybackFn? PlaybackCallback { get; private set; }

    public Func<IntPtr, string, int> SignInNpssoImpl = (_, _) => 0;
    public Func<IntPtr, int> IsSignedInImpl = _ => 0;
    public Func<IntPtr, int> PartyAvailableImpl = _ => 0;
    public Func<IntPtr, string?, int> QrSignInStartImpl = (_, _) => 0;
    public Func<IntPtr, string, int, int> JoinImpl = (_, _, _) => 0;
    public Func<IntPtr, int> LeaveImpl = _ => 0;
    public Func<IntPtr, int> EnableMicrophoneImpl = _ => 0;
    public Func<IntPtr, int> MuteImpl = _ => 0;
    public Func<IntPtr, short[], nuint, int> SendMicrophoneImpl = (_, _, _) => 0;
    public Func<string?> StatusJsonImpl = () => "{\"signed_in\":false}";
    public Func<(string? Json, int Code, string? Error)> FriendsJsonImpl = () => ("[]", 0, null);
    public Func<(string? Json, int Code, string? Error)> InvitationsJsonImpl = () => ("[]", 0, null);
    public Func<(string? Json, int Code, string? Error)> QrStateJsonImpl = () => ("{\"active\":false}", 0, null);
    public Func<IntPtr, string, string, int> AcceptInvitationImpl = (_, _, _) => 0;
    public Func<IntPtr, int, int> StartPartyImpl = (_, _) => 0;
    public Func<IntPtr, string, int> InviteFriendsImpl = (_, _) => 0;

    public IntPtr Open(SquadBridgeNative.SbStatusFn? onStatus, SquadBridgeNative.SbPlaybackFn? onPlayback,
        IntPtr user, out IntPtr errOut)
    {
        StatusCallback = onStatus;
        PlaybackCallback = onPlayback;
        if (OpenThrows is not null)
        {
            throw OpenThrows;
        }
        if (OpenShouldFail)
        {
            errOut = OpenErrorMessage is null ? IntPtr.Zero : Allocate(OpenErrorMessage);
            return IntPtr.Zero;
        }
        errOut = IntPtr.Zero;
        return FakeHandle;
    }

    public void Close(IntPtr bridge) => CloseCallCount++;

    public int SignInNpsso(IntPtr bridge, string npsso) => SignInNpssoImpl(bridge, npsso);

    public void SignOut(IntPtr bridge)
    {
    }

    public int IsSignedIn(IntPtr bridge) => IsSignedInImpl(bridge);

    public int PartyAvailable(IntPtr bridge) => PartyAvailableImpl(bridge);

    public int QrSignInStart(IntPtr bridge, string? deviceName) => QrSignInStartImpl(bridge, deviceName);

    public void QrSignInCancel(IntPtr bridge)
    {
    }

    public int QrStateJson(IntPtr bridge, out IntPtr jsonOut, out IntPtr errOut) =>
        Produce(QrStateJsonImpl(), out jsonOut, out errOut);

    public int Join(IntPtr bridge, string partyId, int bridgeOnly) => JoinImpl(bridge, partyId, bridgeOnly);

    public int Leave(IntPtr bridge) => LeaveImpl(bridge);

    public int EnableMicrophone(IntPtr bridge) => EnableMicrophoneImpl(bridge);

    public int Mute(IntPtr bridge) => MuteImpl(bridge);

    public int SendMicrophone(IntPtr bridge, short[] samples, nuint count) =>
        SendMicrophoneImpl(bridge, samples, count);

    public IntPtr StatusJson(IntPtr bridge)
    {
        string? json = StatusJsonImpl();
        return json is null ? IntPtr.Zero : Allocate(json);
    }

    public void FreeString(IntPtr text)
    {
        FreeStringCallCount++;
        if (text == IntPtr.Zero)
        {
            return;
        }
        if (!_liveAllocations.Remove(text))
        {
            throw new InvalidOperationException(
                "FreeString called on a pointer the fake never allocated, or already freed.");
        }
        Marshal.FreeCoTaskMem(text);
    }

    public int FriendsJson(IntPtr bridge, out IntPtr jsonOut, out IntPtr errOut) =>
        Produce(FriendsJsonImpl(), out jsonOut, out errOut);

    public int InvitationsJson(IntPtr bridge, out IntPtr jsonOut, out IntPtr errOut) =>
        Produce(InvitationsJsonImpl(), out jsonOut, out errOut);

    public int AcceptInvitation(IntPtr bridge, string kind, string sessionId) =>
        AcceptInvitationImpl(bridge, kind, sessionId);

    public int StartParty(IntPtr bridge, int bridgeOnly) => StartPartyImpl(bridge, bridgeOnly);

    public int InviteFriends(IntPtr bridge, string accountIdsCsv) => InviteFriendsImpl(bridge, accountIdsCsv);

    /// <summary>Simulates the bridge pushing a status snapshot from a worker thread.</summary>
    public void RaiseStatus(string statusJson)
    {
        if (StatusCallback is null)
        {
            return;
        }
        IntPtr ptr = Marshal.StringToCoTaskMemUTF8(statusJson);
        try
        {
            StatusCallback(ptr, IntPtr.Zero);
        }
        finally
        {
            Marshal.FreeCoTaskMem(ptr); // status_json is only valid during the call; never sb_free_string'd by us.
        }
    }

    /// <summary>Simulates the bridge pushing a PCM playback frame from a worker thread.</summary>
    public void RaisePlayback(short[] samples)
    {
        if (PlaybackCallback is null)
        {
            return;
        }
        IntPtr ptr = Marshal.AllocHGlobal(samples.Length * sizeof(short));
        try
        {
            Marshal.Copy(samples, 0, ptr, samples.Length);
            PlaybackCallback(ptr, (nuint)samples.Length, IntPtr.Zero);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private int Produce((string? Json, int Code, string? Error) result, out IntPtr jsonOut, out IntPtr errOut)
    {
        jsonOut = result.Json is null ? IntPtr.Zero : Allocate(result.Json);
        errOut = result.Error is null ? IntPtr.Zero : Allocate(result.Error);
        return result.Code;
    }

    private IntPtr Allocate(string text)
    {
        IntPtr ptr = Marshal.StringToCoTaskMemUTF8(text);
        _liveAllocations.Add(ptr);
        return ptr;
    }
}
