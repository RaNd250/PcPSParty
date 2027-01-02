// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.RegularExpressions;

namespace SquadDock.Core.Updates;

/// <summary>Pure decisions for a trusted local installed-closure probe. The
/// adapter must independently verify actual registry/path/ACL/handle facts;
/// never accept these strings or observations from caller IPC.</summary>
public static class InstalledPayloadProbePolicy
{
    public const string AppName = "Squadock.Windows.exe", BuildInfoName = "BUILD-INFO.txt";
    public const int MaxBuildInfoBytes = 16 * 1024, MaxDirectories = 4096;
    public const long MaxFileBytes = 512L * 1024 * 1024, MaxTotalBytes = 1024L * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static string VerifyRegistration(string expectedNativeDirectory, string actualLocation, string uninstallCommand,
        string displayVersion, string expectedVersion)
    {
        _ = GitHubUpdate.ParseVersion(expectedVersion);
        if (string.IsNullOrEmpty(expectedNativeDirectory) || expectedNativeDirectory.EndsWith('\\') ||
            !Regex.IsMatch(expectedNativeDirectory, @"\A[A-Za-z]:\\[^\r\n\x00""/]+\\Squadock\z", RegexOptions.CultureInvariant) ||
            displayVersion != expectedVersion || actualLocation is null || uninstallCommand is null)
            throw new InvalidDataException("Invalid installed registration identity.");
        string location = actualLocation.EndsWith('\\') ? actualLocation[..^1] : actualLocation;
        if (!string.Equals(location, expectedNativeDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unexpected registered installation location.");
        // Exact quoted Inno uninstaller command. No arguments, alternative stem,
        // executable path, quiet command or caller-provided ignore list.
        string prefix = "\"" + expectedNativeDirectory + "\\";
        if (!uninstallCommand.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !uninstallCommand.EndsWith('"'))
            throw new InvalidDataException("Unexpected registered uninstall command.");
        string name = uninstallCommand[prefix.Length..^1];
        if (!Regex.IsMatch(name, @"\Aunins[0-9]{3}\.exe\z", RegexOptions.CultureInvariant))
            throw new InvalidDataException("Unexpected registered uninstaller filename.");
        return name[..^4];
    }

    public static void VerifyBuildInfo(ReadOnlySpan<byte> exactBytes, string expectedVersion, string expectedSourceCommit)
    {
        _ = GitHubUpdate.ParseVersion(expectedVersion);
        if (exactBytes.Length is < 1 or > MaxBuildInfoBytes || expectedSourceCommit is null ||
            !Regex.IsMatch(expectedSourceCommit, @"\A[0-9a-f]{40}\z", RegexOptions.CultureInvariant) || expectedSourceCommit.All(c => c == '0'))
            throw new InvalidDataException("Invalid build identity bounds.");
        try
        {
            // CI Out-File may emit UTF-8 BOM and CRLF. Require strict UTF-8,
            // reject lone CR/control bytes, and exact single identity fields.
            if (exactBytes.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) exactBytes = exactBytes[3..];
            string text = StrictUtf8.GetString(exactBytes).Replace("\r\n", "\n", StringComparison.Ordinal);
            if (text.Any(c => char.IsControl(c) && c is not '\n' and not '\t') || text.Contains('\ufeff'))
                throw new InvalidDataException("Invalid build identity text.");
            string[] lines = text.Split('\n');
            if (lines[0] != "Squadock.Windows — UNSIGNED PUBLIC BETA" ||
                lines.Count(line => line.TrimStart().StartsWith("Version:", StringComparison.OrdinalIgnoreCase)) != 1 ||
                lines.Count(line => line.TrimStart().StartsWith("Commit:", StringComparison.OrdinalIgnoreCase)) != 1 ||
                !lines.Contains("Version: " + expectedVersion, StringComparer.Ordinal) ||
                !lines.Contains("Commit: " + expectedSourceCommit, StringComparer.Ordinal))
                throw new InvalidDataException("Installed BUILD-INFO identity does not match signed expectation.");
        }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("Invalid build identity UTF-8.", ex); }
    }

    public static void VerifyPeIdentity(string expectedVersion, string? product, string? fileVersion, string? productVersion,
        bool nativeX64Pe32PlusExecutable)
    {
        _ = GitHubUpdate.ParseVersion(expectedVersion);
        if (!nativeX64Pe32PlusExecutable || product != "Squadock" || fileVersion != expectedVersion || productVersion != expectedVersion)
            throw new InvalidDataException("Installed native executable identity does not match signed expectation.");
    }

    public static IReadOnlySet<string> ExpectedDirectories(IReadOnlyList<ManagedPayloadEntry> inventory) =>
        ExpectedDirectories(inventory, AppName, BuildInfoName);

    internal static IReadOnlySet<string> ExpectedDirectories(IReadOnlyList<ManagedPayloadEntry> inventory, string executable, string buildInfo)
    {
        if (inventory.Count is < 1 or > ManagedPayloadInventory.MaxFiles ||
            !inventory.Any(e => e.RelativePath == executable) || !inventory.Any(e => e.RelativePath == buildInfo))
            throw new InvalidDataException("Installed inventory lacks required build identity files.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in inventory)
        {
            if (!ManagedPayloadInventory.SafeRelativePath(entry.RelativePath) || !paths.Add(entry.RelativePath))
                throw new InvalidDataException("Invalid installed inventory path.");
            int slash = entry.RelativePath.IndexOf('/');
            while (slash >= 0)
            {
                string directory = entry.RelativePath[..slash];
                if (dirs.TryGetValue(directory, out var existing) && existing != directory)
                    throw new InvalidDataException("Case-aliased installed inventory directory.");
                dirs[directory] = directory;
                if (dirs.Count > MaxDirectories) throw new InvalidDataException("Installed inventory directory count exceeds bounds.");
                slash = entry.RelativePath.IndexOf('/', slash + 1);
            }
        }
        if (dirs.Keys.Any(paths.Contains)) throw new InvalidDataException("Managed inventory file/directory identity conflicts.");
        return new HashSet<string>(dirs.Values, StringComparer.Ordinal);
    }
}
