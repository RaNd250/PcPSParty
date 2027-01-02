// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.RegularExpressions;

namespace SquadDock.Core.Updates;

public sealed record HelperBuildIdentity(int Protocol, string Version, string SourceCommit, bool ExecutionEnabledClaim);

/// <summary>Separate immutable helper bundle identity; protocol and exact PE
/// product are not app version. A verified QA closure is not execution readiness.</summary>
public static class HelperPayloadProbePolicy
{
    public const int Protocol = 2;
    public const string DirectoryName = "Squadock-Beta-Helper", Executable = "Squadock.UpdateHelper.exe", BuildInfo = "HELPER-BUILD-INFO.txt";
    public const string ProductName = "Squadock Update Helper", Version = "2.0.0.0";
    private static readonly UTF8Encoding StrictUtf8 = new(false,true);

    public static IReadOnlySet<string> ExpectedDirectories(IReadOnlyList<ManagedPayloadEntry> entries) =>
        InstalledPayloadProbePolicy.ExpectedDirectories(entries, Executable, BuildInfo);

    public static HelperBuildIdentity VerifyBuildInfo(ReadOnlySpan<byte> exactBytes, int expectedProtocol)
    {
        if (expectedProtocol != Protocol || exactBytes.Length is < 1 or > InstalledPayloadProbePolicy.MaxBuildInfoBytes)
            throw new InvalidDataException("Invalid helper protocol or identity bounds.");
        try
        {
            if (exactBytes.StartsWith(new byte[] { 0xef,0xbb,0xbf })) exactBytes = exactBytes[3..];
            string text = StrictUtf8.GetString(exactBytes).Replace("\r\n","\n",StringComparison.Ordinal);
            if (text.Any(c => char.IsControl(c) && c is not '\n' and not '\t') || text.Contains('\ufeff')) throw new InvalidDataException("Invalid helper build text.");
            string[] lines = text.Split('\n');
            string Field(string label)
            {
                var matching = lines.Where(x => x.TrimStart().StartsWith(label + ":",StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matching.Length != 1 || !matching[0].StartsWith(label + ": ", StringComparison.Ordinal)) throw new InvalidDataException("Invalid helper metadata field.");
                return matching[0][(label.Length + 2)..];
            }
            string protocol = Field("Protocol"), version = Field("Version"), source = Field("Commit"), execution = Field("ExecutionEnabled");
            if (protocol != "2" || version != Version || !Regex.IsMatch(source,@"\A[0-9a-f]{40}\z",RegexOptions.CultureInvariant) || source.All(c=>c=='0'))
                throw new InvalidDataException("Helper build identity does not match enrolled protocol.");
            // QA artifact is intentionally disabled. A distinct reviewed future
            // production header may claim capability, but the claim alone cannot
            // authorize execution or establish authenticated helper readiness.
            bool enabled = execution == "true" && lines[0] == "Squadock.UpdateHelper — PROTECTED UPDATE HELPER";
            if (!enabled && (execution != "false" || lines[0] != "Squadock.UpdateHelper — DISABLED QA FOUNDATION"))
                throw new InvalidDataException("Invalid helper execution capability metadata.");
            return new(Protocol,version,source,enabled);
        }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("Invalid helper metadata UTF-8.",ex); }
    }

    public static void VerifyPeIdentity(string? product, string? fileVersion, string? productVersion, bool nativeX64Pe32PlusExecutable)
    {
        if (!nativeX64Pe32PlusExecutable || product != ProductName || fileVersion != Version || productVersion != Version)
            throw new InvalidDataException("Helper PE does not match independent protocol identity.");
    }
}
