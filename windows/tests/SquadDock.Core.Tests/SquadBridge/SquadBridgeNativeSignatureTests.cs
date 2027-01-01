// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using System.Runtime.InteropServices;
using SquadDock.Core.SquadBridge;
using Xunit;

namespace SquadDock.Core.Tests.SquadBridge;

/// <summary>
/// Confirms every sb_* export in native/chiaki-party/squadbridge.h has a
/// matching P/Invoke declaration in SquadBridgeNative with the right calling
/// convention and library name, so a renamed or removed header export fails
/// CI instead of failing silently at runtime with an
/// EntryPointNotFoundException against the real DLL.
/// </summary>
public class SquadBridgeNativeSignatureTests
{
    private static readonly string[] ExpectedExports =
    {
        "sb_open", "sb_close", "sb_sign_in_npsso", "sb_sign_out", "sb_is_signed_in",
        "sb_party_available", "sb_qr_sign_in_start", "sb_qr_sign_in_cancel", "sb_qr_state_json",
        "sb_join", "sb_leave", "sb_enable_microphone", "sb_mute", "sb_send_microphone",
        "sb_status_json", "sb_free_string", "sb_friends_json", "sb_invitations_json",
        "sb_accept_invitation", "sb_start_party", "sb_invite_friends",
    };

    [Fact]
    public void ExportedFunctionNames_MatchesTheHeaderExactly()
    {
        Assert.Equal(ExpectedExports.OrderBy(n => n, StringComparer.Ordinal),
            SquadBridgeNative.ExportedFunctionNames.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(ExpectedExportNames))]
    public void EachExport_HasAMatchingCdeclPInvokeDeclaration(string exportName)
    {
        MethodInfo? method = typeof(SquadBridgeNative).GetMethod(exportName,
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.True(method is not null, $"Missing P/Invoke declaration for {exportName}.");
        Assert.True(method!.IsStatic);

        DllImportAttribute? dllImport = method.GetCustomAttribute<DllImportAttribute>();
        Assert.True(dllImport is not null, $"{exportName} is missing [DllImport].");
        Assert.Equal(SquadBridgeNative.LibraryName, dllImport!.Value);
        Assert.Equal(CallingConvention.Cdecl, dllImport.CallingConvention);
        Assert.Equal(exportName, dllImport.EntryPoint ?? method.Name);
    }

    public static IEnumerable<object[]> ExpectedExportNames() => ExpectedExports.Select(n => new object[] { n });
}
