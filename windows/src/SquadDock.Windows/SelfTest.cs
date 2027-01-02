// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using SquadDock.Core.Psn;

namespace SquadDock.Windows;

/// <summary>
/// Headless CI smoke test: `Squadock.Windows.exe --self-test` exits 0 once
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
            ("fixtureExcluded", typeof(SelfTest).Assembly.GetType("SquadDock.Windows.QaFixtureBridge") is null, "shipping artifact must not contain synthetic UI fixture code"),
            CheckSquadBridgeExports(),
            CheckPsnAuthorizeUrl(),
            CheckXamlResourcesPresent(),
            CheckVoiceRecording(),
            CheckProtectedBetaAcl(),
            CheckBetaPipeAcl(),
        };

        bool ok = checks.All(c => c.Passed);
        Console.WriteLine(BuildSummaryJson(ok, checks));
        return ok ? 0 : 1;
    }

    private static (string, bool, string) CheckProtectedBetaAcl()
    {
        try { return ("protectedBetaAclPolicy", Desktop.ProtectedBetaStageAcl.SelfTest() && Desktop.ProtectedBetaJournalAnchor.SelfTest(), "synthetic ACL and anchor decisions only; no machine writes or elevation"); }
        catch (Exception) { return ("protectedBetaAclPolicy", false, "synthetic ACL decision failed"); }
    }

    private static (string, bool, string) CheckBetaPipeAcl()
    {
        try { return ("betaPipeAclPolicy", Desktop.BetaPipeNative.SelfTest(), "synthetic pipe flags and ACL only; no IPC, process launch or elevation"); }
        catch (Exception) { return ("betaPipeAclPolicy", false, "synthetic pipe ACL decision failed"); }
    }

    private static (string, bool, string) CheckVoiceRecording()
    {
        // Synthetic PCM only in a unique temporary directory; no operator's Documents, devices or PSN.
        string root = Path.Combine(Path.GetTempPath(), "SquadDock-voice-smoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var recording = SquadDock.Core.Audio.PartyVoiceRecording.TryStart(root, DateTimeOffset.UtcNow, true, out _);
            if (recording is null || !recording.TryAppend(new byte[] { 1, 2, 3, 4 }))
                return ("voiceRecording", false, "synthetic recorder unavailable");
            recording.Finish();
            byte[] wave = File.ReadAllBytes(recording.FilePath);
            bool valid = recording.IsFinalized && !recording.IsActive && wave.Length == 48 &&
                wave.AsSpan(0, 4).SequenceEqual("RIFF"u8) && wave.AsSpan(8, 4).SequenceEqual("WAVE"u8) &&
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(24, 4)) == 48000 &&
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(40, 4)) == 4 &&
                wave.AsSpan(44).SequenceEqual(new byte[] { 1, 2, 3, 4 });
            return ("voiceRecording", valid, valid ? "synthetic WAV finalized" : "invalid synthetic WAV");
        }
        catch (Exception) { return ("voiceRecording", false, "synthetic WAV check failed"); }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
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
    /// Known 8-byte ASCII magic signatures observed at offset 0 of a
    /// Windows App SDK / MRT Core resource index (<c>resources.pri</c>):
    /// <c>mrm_pri0</c> (schema version 0), <c>mrm_pri1</c> (version 1) and
    /// <c>mrm_pri2</c> (version 2, what current `makepri`/MSBuild tooling
    /// emits). Checked literally rather than by version number because the
    /// header format itself is undocumented; these are the only signatures
    /// that have been observed in practice.
    /// </summary>
    private static readonly byte[][] KnownPriMagicSignatures =
    {
        Encoding.ASCII.GetBytes("mrm_pri0"),
        Encoding.ASCII.GetBytes("mrm_pri1"),
        Encoding.ASCII.GetBytes("mrm_pri2"),
    };

    /// <summary>
    /// Compiled XAML page names (<c>App.xaml</c>/<c>MainWindow.xaml</c> →
    /// <c>App.xbf</c>/<c>MainWindow.xbf</c>, see
    /// SquadDock.Windows/App.xaml and MainWindow.xaml) that a WinUI 3 MRT Core
    /// resource index stores as resource-map entry names. Verified against a
    /// real published <c>resources.pri</c> (CI run 53149587439): the name
    /// strings are stored as 8-bit (ASCII/UTF-8) text, not UTF-16LE, so
    /// <see cref="ContainsByteString"/> searches for the ASCII/UTF-8 encoding
    /// (it also accepts a UTF-16LE match, in case a future schema version
    /// switches encodings) — the PRI binary layout itself is undocumented
    /// (see the class remarks on <see cref="KnownPriMagicSignatures"/>), so
    /// this searches for the raw name bytes directly rather than parsing them
    /// out of a resource map schema, which makes it resilient to schema
    /// differences that would break a structural parse.
    ///
    /// These names and the magic check are
    /// <em>preliminary diagnostics only</em> (see
    /// <see cref="CheckXamlResourcesPresent"/>): a third review round found a
    /// genuine, independently supplied 1,337,048-byte <c>resources.pri</c>
    /// whose first 16 KiB — padded with zero bytes back out to the original
    /// length, or left at 16 KiB — retains a valid magic and both of these
    /// name strings (they live at byte offsets ~10,393 and ~10,520) while
    /// discarding ~98.8% of the real index. Neither a byte-substring match
    /// nor any file-size floor can distinguish that fixture from a genuine
    /// index, so none of them gate the pass/fail result any more.
    /// </summary>
    private static readonly string[] RequiredXamlResourceNames = { "App.xbf", "MainWindow.xbf" };

    /// <summary>
    /// Checks the actual published WinUI 3 resource output, not managed
    /// manifest resources (<c>Assembly.GetManifestResourceNames()</c> checks
    /// an unrelated mechanism and would pass even with a gutted UI: see
    /// docs/csharp-port.md). In an unpackaged (<c>WindowsPackageType=None</c>)
    /// publish, the compiled XAML/PRI index always lands as
    /// <c>resources.pri</c> next to the executable; compiled page markup
    /// (<c>*.xbf</c>) is embedded inside it rather than published as loose
    /// files.
    ///
    /// The pass/fail decision rests on a SHA-256 content check, not on the
    /// magic/size/name sniffs above: <c>SquadDock.Windows.csproj</c>'s
    /// <c>WriteResourcesPriHash</c> target runs <c>AfterTargets="Publish"</c>
    /// and writes <c>resources.pri.sha256</c> (the lowercase hex SHA-256 of
    /// the just-published <c>resources.pri</c>) next to it. This check
    /// recomputes that hash from the file on disk and requires it to match
    /// the manifest exactly. Any truncation, zero-padding, corruption or
    /// replacement changes the hash, so this passes if and only if
    /// <c>resources.pri</c> is byte-for-byte what was actually published —
    /// unlike a structural or substring sniff, there is no partial input that
    /// can satisfy it. A missing <c>resources.pri</c> or a missing/mismatched
    /// manifest both fail closed.
    ///
    /// An MRT Core structural load (<c>Microsoft.Windows.ApplicationModel.
    /// Resources.ResourceManager</c>) was considered first and rejected for
    /// this milestone: this repository cannot build or run the WinUI project
    /// outside the Windows CI runner, so its exact behavior (in particular,
    /// whether the public API surface exposes enough of an embedded-data
    /// candidate's payload, as opposed to just its index entry, to notice
    /// corruption confined to the data section) could not be verified here.
    /// A hash check needs no such runtime assumption and is exactly as strong
    /// against every input in the table above.
    /// </summary>
    private static (string, bool, string) CheckXamlResourcesPresent()
    {
        try
        {
            string priPath = Path.Combine(AppContext.BaseDirectory, "resources.pri");
            string manifestPath = priPath + ".sha256";

            if (!File.Exists(priPath))
            {
                return ("xamlResourcesPresent", false, $"resources.pri not found at {priPath}");
            }

            byte[] bytes = File.ReadAllBytes(priPath);

            int magicLength = KnownPriMagicSignatures[0].Length;
            bool knownMagic = bytes.Length >= magicLength &&
                KnownPriMagicSignatures.Any(signature => bytes.AsSpan(0, magicLength).SequenceEqual(signature));
            string[] missingNames = RequiredXamlResourceNames.Where(name => !ContainsByteString(bytes, name)).ToArray();
            string diagnostics = $"magic={(knownMagic ? "recognized" : "unrecognized")}, size={bytes.Length} bytes, " +
                $"names={(missingNames.Length == 0 ? "all present" : "missing " + string.Join(", ", missingNames))}";

            if (!File.Exists(manifestPath))
            {
                return ("xamlResourcesPresent", false,
                    $"resources.pri.sha256 manifest not found at {manifestPath}; cannot verify resources.pri " +
                    $"integrity ({diagnostics})");
            }

            string manifestHash = File.ReadAllText(manifestPath).Trim().ToLowerInvariant();
            string actualHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

            if (!string.Equals(manifestHash, actualHash, StringComparison.Ordinal))
            {
                return ("xamlResourcesPresent", false,
                    $"resources.pri at {priPath} does not match its published SHA-256 manifest (expected " +
                    $"{manifestHash}, computed {actualHash}; {diagnostics})");
            }

            return ("xamlResourcesPresent", true,
                $"resources.pri present ({bytes.Length} bytes) and matches its published SHA-256 manifest " +
                $"({diagnostics})");
        }
        catch (Exception ex)
        {
            return ("xamlResourcesPresent", false, ex.Message);
        }
    }

    /// <summary>
    /// Byte-level substring search for <paramref name="value"/> within
    /// <paramref name="haystack"/>, checked as both ASCII/UTF-8 (how a real
    /// published <c>resources.pri</c> actually stores resource-map entry
    /// names — verified against CI run 53149587439's artifact) and UTF-16LE
    /// (accepted too, in case a future schema version switches encodings).
    /// </summary>
    private static bool ContainsByteString(byte[] haystack, string value) =>
        ContainsBytes(haystack, Encoding.UTF8.GetBytes(value)) ||
        ContainsBytes(haystack, Encoding.Unicode.GetBytes(value));

    private static bool ContainsBytes(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length)
        {
            return false;
        }

        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle))
            {
                return true;
            }
        }

        return false;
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
