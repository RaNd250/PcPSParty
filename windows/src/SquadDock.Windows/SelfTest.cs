// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using System.Text;
using SquadDock.Core.Psn;

namespace SquadDock.Windows;

/// <summary>
/// Headless CI smoke test: `SquadDock.Windows.exe --self-test` exits 0 once
/// the compiled executable, its SquadDock.Core dependency and its WinUI/XAML
/// resources are all present and loadable. It never calls
/// <see cref="Microsoft.UI.Xaml.Application.Start"/>, so it runs reliably on
/// a headless windows-latest GitHub Actions runner with no interactive
/// desktop or XAML island available (see Program.cs, which checks for
/// --self-test before Application.Start ever runs).
/// </summary>
internal static class SelfTest
{
    private static readonly string[] ExpectedSquadBridgeExports =
    {
        "sb_open", "sb_close", "sb_sign_in_npsso", "sb_sign_out", "sb_is_signed_in",
        "sb_party_available", "sb_qr_sign_in_start", "sb_qr_sign_in_cancel", "sb_qr_state_json",
        "sb_join", "sb_leave", "sb_enable_microphone", "sb_mute", "sb_send_microphone",
        "sb_status_json", "sb_free_string", "sb_friends_json", "sb_invitations_json",
        "sb_accept_invitation", "sb_start_party", "sb_invite_friends",
    };

    public static int Run()
    {
        var checks = new List<(string Name, bool Passed, string Detail)>
        {
            CheckCoreAssemblyLoaded(),
            CheckSquadBridgeExports(),
            CheckPsnAuthorizeUrl(),
            CheckXamlResourcesPresent(),
        };

        bool ok = checks.All(c => c.Passed);
        Console.WriteLine(BuildSummaryJson(ok, checks));
        return ok ? 0 : 1;
    }

    private static (string, bool, string) CheckCoreAssemblyLoaded()
    {
        try
        {
            Assembly coreAssembly = typeof(PsnAuthConfig).Assembly;
            return ("coreAssemblyLoaded", true, coreAssembly.GetName().Name ?? "SquadDock.Core");
        }
        catch (Exception ex)
        {
            return ("coreAssemblyLoaded", false, ex.Message);
        }
    }

    /// <summary>
    /// Confirms SquadDock.Core.SquadBridge.SquadBridgeNative still declares a
    /// P/Invoke method for every sb_* export, without loading the native
    /// squadbridge DLL itself (reflection sees the declaration; it never
    /// invokes it, so this passes even when no native bundle is present).
    /// </summary>
    private static (string, bool, string) CheckSquadBridgeExports()
    {
        try
        {
            Type? nativeType =
                typeof(PsnAuthConfig).Assembly.GetType("SquadDock.Core.SquadBridge.SquadBridgeNative");
            if (nativeType is null)
            {
                return ("squadBridgeExports", false, "SquadBridgeNative type not found");
            }
            int found = ExpectedSquadBridgeExports.Count(name =>
                nativeType.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static) is not null);
            return ("squadBridgeExports", found == ExpectedSquadBridgeExports.Length,
                $"{found}/{ExpectedSquadBridgeExports.Length} P/Invoke declarations found");
        }
        catch (Exception ex)
        {
            return ("squadBridgeExports", false, ex.Message);
        }
    }

    private static (string, bool, string) CheckPsnAuthorizeUrl()
    {
        try
        {
            var client = new PsnOAuthClient(new UnusedTransport());
            string url = client.BuildAuthorizeUrl();
            bool ok = url.StartsWith(PsnAuthConfig.AuthorizeUrl, StringComparison.Ordinal)
                      && url.Contains("duid=", StringComparison.Ordinal);
            return ("psnAuthorizeUrl", ok, ok ? "generated" : url);
        }
        catch (Exception ex)
        {
            return ("psnAuthorizeUrl", false, ex.Message);
        }
    }

    /// <summary>
    /// Checks the actual published WinUI 3 resource output, not managed
    /// manifest resources (<c>Assembly.GetManifestResourceNames()</c> checks
    /// an unrelated mechanism and would pass even with a gutted UI: see
    /// docs/csharp-port.md). In an unpackaged (<c>WindowsPackageType=None</c>)
    /// publish, the compiled XAML/PRI index always lands as
    /// <c>resources.pri</c> next to the executable; compiled page markup
    /// (<c>*.xbf</c>) is embedded inside it rather than published as loose
    /// files, so resources.pri existing and being non-empty is both necessary
    /// and sufficient evidence that XAML compilation and resource packaging
    /// actually ran — and it reliably fails the moment resources.pri is
    /// deleted, which CI verifies with a dedicated negative test.
    /// </summary>
    private static (string, bool, string) CheckXamlResourcesPresent()
    {
        try
        {
            string priPath = Path.Combine(AppContext.BaseDirectory, "resources.pri");
            if (!File.Exists(priPath))
            {
                return ("xamlResourcesPresent", false, $"resources.pri not found at {priPath}");
            }
            long length = new FileInfo(priPath).Length;
            if (length <= 0)
            {
                return ("xamlResourcesPresent", false, $"resources.pri is empty at {priPath}");
            }
            return ("xamlResourcesPresent", true, $"resources.pri present ({length} bytes)");
        }
        catch (Exception ex)
        {
            return ("xamlResourcesPresent", false, ex.Message);
        }
    }

    private static string BuildSummaryJson(bool ok, List<(string Name, bool Passed, string Detail)> checks)
    {
        var builder = new StringBuilder();
        builder.Append("{\"selfTest\":\"").Append(ok ? "ok" : "failed").Append("\",\"checks\":{");
        for (int i = 0; i < checks.Count; i++)
        {
            (string name, bool passed, string detail) = checks[i];
            if (i > 0)
            {
                builder.Append(',');
            }
            builder.Append('"').Append(name).Append("\":{\"passed\":").Append(passed ? "true" : "false")
                .Append(",\"detail\":\"").Append(EscapeJson(detail)).Append("\"}");
        }
        builder.Append("}}");
        return builder.ToString();
    }

    private static string EscapeJson(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ").Replace("\r", " ");

    /// <summary>The self-test never sends a real request; BuildAuthorizeUrl needs no transport call.</summary>
    private sealed class UnusedTransport : IPsnHttpTransport
    {
        public Task<PsnHttpResponse> SendAsync(PsnHttpRequest request, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Self-test never sends network requests.");
    }
}
