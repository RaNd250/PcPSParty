// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using System.Runtime.InteropServices;

namespace SquadDock.Core.SquadBridge;

/// <summary>
/// Raw P/Invoke declarations for native/chiaki-party/squadbridge.h. Every
/// sb_* export is declared here with its exact C signature: an opaque
/// <c>SbBridge*</c> is an <see cref="IntPtr"/>, UTF-8 strings use
/// <see cref="UnmanagedType.LPUTF8Str"/> marshaling, and heap-allocated
/// <c>char*</c>/<c>char**</c> results stay as <see cref="IntPtr"/> so callers
/// can choose whether and how to free them (native's static error messages
/// are never freed; its heap JSON payloads must go through
/// <see cref="sb_free_string"/>). CallingConvention.Cdecl matches the GCC/
/// MinGW build of the bridge; there is no stdcall export anywhere in the ABI.
/// </summary>
internal static class SquadBridgeNative
{
    // Resolved by the .NET native library loader: "squaddock_party_bridge_shared"
    // on Linux/macOS probes libsquaddock_party_bridge_shared.{so,dylib}, matching
    // the shared target names pcpsparty/squadbridge.py already loads. Windows has
    // no equivalent "lib" prefix convention built into the default probing, and
    // the project's MinGW CI build produces libsquaddock_party_bridge_shared.dll
    // (see native/chiaki-party/CMakeLists.txt / party-bridge-windows-full.yml), so
    // SquadBridgeLibraryResolver below is registered to also probe that name.
    internal const string LibraryName = "squaddock_party_bridge_shared";

    // A static constructor runs at most once, before the first access to any
    // static member of this type (including the first sb_* P/Invoke call), so
    // registering the resolver here guarantees it is in place before .NET ever
    // attempts to load LibraryName.
    static SquadBridgeNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(SquadBridgeNative).Assembly, SquadBridgeLibraryResolver.Resolve);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void SbStatusFn(IntPtr statusJsonUtf8, IntPtr user);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void SbPlaybackFn(IntPtr samples, nuint count, IntPtr user);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr sb_open(SbStatusFn? onStatus, SbPlaybackFn? onPlayback, IntPtr user,
        out IntPtr errOut);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void sb_close(IntPtr bridge);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_sign_in_npsso(IntPtr bridge,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string npsso);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void sb_sign_out(IntPtr bridge);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_is_signed_in(IntPtr bridge);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_party_available(IntPtr bridge);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_qr_sign_in_start(IntPtr bridge,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? deviceName);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void sb_qr_sign_in_cancel(IntPtr bridge);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_qr_state_json(IntPtr bridge, out IntPtr jsonOut, out IntPtr errOut);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_join(IntPtr bridge,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string partyId, int bridgeOnly);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_leave(IntPtr bridge);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_enable_microphone(IntPtr bridge);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_mute(IntPtr bridge);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_send_microphone(IntPtr bridge, short[] samples, nuint count);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr sb_status_json(IntPtr bridge);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void sb_free_string(IntPtr text);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_friends_json(IntPtr bridge, out IntPtr jsonOut, out IntPtr errOut);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_invitations_json(IntPtr bridge, out IntPtr jsonOut, out IntPtr errOut);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_accept_invitation(IntPtr bridge,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string kind,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string sessionId);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_start_party(IntPtr bridge, int bridgeOnly);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_invite_friends(IntPtr bridge,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string accountIdsCsv);

    /// <summary>The 20 exported sb_* function names, for CI/self-test ABI coverage checks.</summary>
    internal static readonly string[] ExportedFunctionNames =
    {
        nameof(sb_open), nameof(sb_close), nameof(sb_sign_in_npsso), nameof(sb_sign_out),
        nameof(sb_is_signed_in), nameof(sb_party_available), nameof(sb_qr_sign_in_start),
        nameof(sb_qr_sign_in_cancel), nameof(sb_qr_state_json), nameof(sb_join), nameof(sb_leave),
        nameof(sb_enable_microphone), nameof(sb_mute), nameof(sb_send_microphone),
        nameof(sb_status_json), nameof(sb_free_string), nameof(sb_friends_json),
        nameof(sb_invitations_json), nameof(sb_accept_invitation), nameof(sb_start_party),
        nameof(sb_invite_friends),
    };
}

/// <summary>
/// The native call surface as an injectable table, so
/// <see cref="SquadBridgeClient"/>'s marshaling, error mapping, callback
/// delivery and disposal logic can be exercised in tests without the real
/// squadbridge DLL. <see cref="SquadBridgeNativeApi"/> is the only production
/// implementation and delegates 1:1 to <see cref="SquadBridgeNative"/>.
/// </summary>
internal interface ISquadBridgeNativeApi
{
    IntPtr Open(SquadBridgeNative.SbStatusFn? onStatus, SquadBridgeNative.SbPlaybackFn? onPlayback,
        IntPtr user, out IntPtr errOut);

    void Close(IntPtr bridge);

    int SignInNpsso(IntPtr bridge, string npsso);

    void SignOut(IntPtr bridge);

    int IsSignedIn(IntPtr bridge);

    int PartyAvailable(IntPtr bridge);

    int QrSignInStart(IntPtr bridge, string? deviceName);

    void QrSignInCancel(IntPtr bridge);

    int QrStateJson(IntPtr bridge, out IntPtr jsonOut, out IntPtr errOut);

    int Join(IntPtr bridge, string partyId, int bridgeOnly);

    int Leave(IntPtr bridge);

    int EnableMicrophone(IntPtr bridge);

    int Mute(IntPtr bridge);

    int SendMicrophone(IntPtr bridge, short[] samples, nuint count);

    IntPtr StatusJson(IntPtr bridge);

    void FreeString(IntPtr text);

    int FriendsJson(IntPtr bridge, out IntPtr jsonOut, out IntPtr errOut);

    int InvitationsJson(IntPtr bridge, out IntPtr jsonOut, out IntPtr errOut);

    int AcceptInvitation(IntPtr bridge, string kind, string sessionId);

    int StartParty(IntPtr bridge, int bridgeOnly);

    int InviteFriends(IntPtr bridge, string accountIdsCsv);
}

/// <summary>Production <see cref="ISquadBridgeNativeApi"/>: thin 1:1 calls into <see cref="SquadBridgeNative"/>.</summary>
internal sealed partial class SquadBridgeNativeApi : ISquadBridgeNativeApi, IConversationNativeApi
{
    public IntPtr Open(SquadBridgeNative.SbStatusFn? onStatus, SquadBridgeNative.SbPlaybackFn? onPlayback,
        IntPtr user, out IntPtr errOut) => SquadBridgeNative.sb_open(onStatus, onPlayback, user, out errOut);

    public void Close(IntPtr bridge) => SquadBridgeNative.sb_close(bridge);

    public int SignInNpsso(IntPtr bridge, string npsso) => SquadBridgeNative.sb_sign_in_npsso(bridge, npsso);

    public void SignOut(IntPtr bridge) => SquadBridgeNative.sb_sign_out(bridge);

    public int IsSignedIn(IntPtr bridge) => SquadBridgeNative.sb_is_signed_in(bridge);

    public int PartyAvailable(IntPtr bridge) => SquadBridgeNative.sb_party_available(bridge);

    public int QrSignInStart(IntPtr bridge, string? deviceName) =>
        SquadBridgeNative.sb_qr_sign_in_start(bridge, deviceName);

    public void QrSignInCancel(IntPtr bridge) => SquadBridgeNative.sb_qr_sign_in_cancel(bridge);

    public int QrStateJson(IntPtr bridge, out IntPtr jsonOut, out IntPtr errOut) =>
        SquadBridgeNative.sb_qr_state_json(bridge, out jsonOut, out errOut);

    public int Join(IntPtr bridge, string partyId, int bridgeOnly) =>
        SquadBridgeNative.sb_join(bridge, partyId, bridgeOnly);

    public int Leave(IntPtr bridge) => SquadBridgeNative.sb_leave(bridge);

    public int EnableMicrophone(IntPtr bridge) => SquadBridgeNative.sb_enable_microphone(bridge);

    public int Mute(IntPtr bridge) => SquadBridgeNative.sb_mute(bridge);

    public int SendMicrophone(IntPtr bridge, short[] samples, nuint count) =>
        SquadBridgeNative.sb_send_microphone(bridge, samples, count);

    public IntPtr StatusJson(IntPtr bridge) => SquadBridgeNative.sb_status_json(bridge);

    public void FreeString(IntPtr text) => SquadBridgeNative.sb_free_string(text);

    public int FriendsJson(IntPtr bridge, out IntPtr jsonOut, out IntPtr errOut) =>
        SquadBridgeNative.sb_friends_json(bridge, out jsonOut, out errOut);

    public int InvitationsJson(IntPtr bridge, out IntPtr jsonOut, out IntPtr errOut) =>
        SquadBridgeNative.sb_invitations_json(bridge, out jsonOut, out errOut);

    public int AcceptInvitation(IntPtr bridge, string kind, string sessionId) =>
        SquadBridgeNative.sb_accept_invitation(bridge, kind, sessionId);

    public int StartParty(IntPtr bridge, int bridgeOnly) => SquadBridgeNative.sb_start_party(bridge, bridgeOnly);

    public int InviteFriends(IntPtr bridge, string accountIdsCsv) =>
        SquadBridgeNative.sb_invite_friends(bridge, accountIdsCsv);
}

/// <summary>
/// Resolves <see cref="SquadBridgeNative.LibraryName"/> on Windows by probing
/// both the plain DLL name and the MinGW/GCC-style "lib"-prefixed DLL name
/// that the project's Windows native build actually produces. Registered once
/// via <see cref="NativeLibrary.SetDllImportResolver"/> by
/// <see cref="SquadBridgeNative"/>'s static constructor, before any sb_*
/// P/Invoke call can run.
///
/// Only absolute paths under <see cref="AppContext.BaseDirectory"/> are ever
/// tried: <see cref="NativeLibrary.TryLoad(string, out IntPtr)"/> with an
/// absolute path loads exactly that file and performs no further probing.
/// Unlike the earlier version of this resolver, there is no second attempt
/// with a bare file name, because that overload falls through to the OS
/// loader's normal search order (which can include the process's current
/// working directory and PATH) — an untrusted-DLL planting risk for an
/// interop surface with this name. If neither application-local candidate
/// loads, this fails closed: it throws <see cref="DllNotFoundException"/>
/// instead of returning <see cref="IntPtr.Zero"/>, so the CLR never falls
/// back to its own default probing (which, even constrained by the
/// assembly-level <see cref="DefaultDllImportSearchPathsAttribute"/> in
/// AssemblyInfo.cs to <c>ApplicationDirectory | SafeDirectories</c>, would
/// still search Windows' System32/system directories — broader than an
/// application-local-only policy). <see cref="SquadBridgeClient.TryOpen"/>
/// already catches <see cref="DllNotFoundException"/> from the underlying
/// P/Invoke call and turns it into a <c>(null, reason)</c> result, so this
/// does not change that public contract.
/// </summary>
internal static class SquadBridgeLibraryResolver
{
    /// <summary>
    /// Candidate file names for <paramref name="libraryName"/> on Windows, in
    /// probe order: the plain name first (matches a future official build),
    /// then the "lib"-prefixed MinGW/GCC name CI currently produces.
    /// </summary>
    internal static IReadOnlyList<string> GetCandidateFileNames(string libraryName) => new[]
    {
        libraryName + ".dll",
        "lib" + libraryName + ".dll",
    };

    /// <summary>
    /// Candidate file names from <see cref="GetCandidateFileNames"/>, each
    /// resolved to an absolute path under <see cref="AppContext.BaseDirectory"/>.
    /// Exposed separately so tests can verify path construction without
    /// touching the filesystem or <see cref="NativeLibrary"/>.
    /// </summary>
    internal static IReadOnlyList<string> GetCandidateAbsolutePaths(string libraryName) =>
        GetCandidateFileNames(libraryName)
            .Select(name => Path.Combine(AppContext.BaseDirectory, name))
            .ToArray();

    /// <summary>Matches the shape of <see cref="NativeLibrary.TryLoad(string, out IntPtr)"/>, injectable for tests.</summary>
    internal delegate bool TryLoadLibrary(string path, out IntPtr handle);

    /// <summary>
    /// The <see cref="DllImportResolver"/> callback registered for this
    /// assembly. Delegates the actual decision to <see cref="ResolveCore"/>
    /// so it can be exercised offline without touching the real native
    /// loader or <see cref="OperatingSystem.IsWindows"/>.
    /// </summary>
    internal static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath) =>
        ResolveCore(libraryName, OperatingSystem.IsWindows(), NativeLibrary.TryLoad);

    /// <summary>
    /// Testable resolution policy, parameterized on the OS check and the
    /// native load call so offline tests can exercise every branch:
    /// <list type="bullet">
    /// <item>Any library name other than <see cref="SquadBridgeNative.LibraryName"/>
    /// is untouched: returns <see cref="IntPtr.Zero"/> so the CLR uses its
    /// normal default probing.</item>
    /// <item>On a non-Windows <paramref name="isWindows"/>, also returns
    /// <see cref="IntPtr.Zero"/> untouched — the default loader on Linux/macOS
    /// already knows the "lib"+".so"/".dylib" convention.</item>
    /// <item>On Windows, for the recognized library name: tries each
    /// application-local candidate in order and returns the first handle
    /// that loads.</item>
    /// <item>On Windows, for the recognized library name, if neither
    /// candidate loads: fails closed by throwing
    /// <see cref="DllNotFoundException"/> with a sanitized message (no file
    /// paths), rather than returning <see cref="IntPtr.Zero"/> and letting
    /// the CLR fall back to broader default probing.</item>
    /// </list>
    /// </summary>
    internal static IntPtr ResolveCore(string libraryName, bool isWindows, TryLoadLibrary tryLoad)
    {
        if (!string.Equals(libraryName, SquadBridgeNative.LibraryName, StringComparison.Ordinal) || !isWindows)
        {
            return IntPtr.Zero;
        }

        foreach (string candidatePath in GetCandidateAbsolutePaths(libraryName))
        {
            if (tryLoad(candidatePath, out IntPtr handle))
            {
                return handle;
            }
        }

        throw new DllNotFoundException(
            "squadbridge native library was not found in the application directory");
    }
}
