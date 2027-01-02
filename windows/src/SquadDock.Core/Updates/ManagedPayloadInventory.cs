// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SquadDock.Core.Updates;

public enum ManagedInventoryKind { App, Helper }

public sealed record ManagedPayloadEntry(string RelativePath, string Sha256);
/// <summary>Canonical exact managed-file inventory distributed inside the verified
/// installer. A future protected Windows probe must independently hash ordinary,
/// non-reparse files through pinned handles. The signed manifest supplies the
/// expected inventory digest; this parser never grants launch authorization.</summary>
public static class ManagedPayloadInventory
{
    public const string FileName = "PACKAGE-FILES.SHA256";
    public const string HelperFileName = "HELPER-FILES.SHA256";
    public static string FileNameFor(ManagedInventoryKind kind) => kind switch
    {
        ManagedInventoryKind.App => FileName,
        ManagedInventoryKind.Helper => HelperFileName,
        _ => throw new InvalidDataException("Invalid managed inventory kind.")
    };
    public const int MaxBytes = 1024 * 1024, MaxFiles = 4096, MaxPathChars = 240;
    private static readonly UTF8Encoding StrictUtf8 = new(false,true);
    private static readonly Regex Segment = new(@"\A[A-Za-z0-9._+\-]+\z", RegexOptions.CultureInvariant);
    private static readonly Regex Digest = new(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
    private static readonly Regex Device = new(@"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public static bool SafeRelativePath(string? path)
    {
        if (path is null || path.Length is < 1 or > MaxPathChars) return false;
        foreach (string part in path.Split('/'))
        {
            if (!Segment.IsMatch(part) || part is "." or ".." || part.EndsWith('.') || Device.IsMatch(part.Split('.')[0])) return false;
        }
        return true;
    }
    public static IReadOnlyList<ManagedPayloadEntry> ParseVerified(ReadOnlySpan<byte> exactInventoryBytes, string expectedSha256, ManagedInventoryKind kind = ManagedInventoryKind.App)
    {
        _ = FileNameFor(kind);
        if (exactInventoryBytes.Length is < 1 or > MaxBytes || !Digest.IsMatch(expectedSha256)) throw new InvalidDataException("Invalid managed inventory bounds.");
        byte[] snapshot = exactInventoryBytes.ToArray();
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(snapshot), Convert.FromHexString(expectedSha256)))
            throw new CryptographicException("Managed inventory does not match signed digest.");
        string text;
        try { text = StrictUtf8.GetString(snapshot); } catch (DecoderFallbackException ex) { throw new InvalidDataException("Invalid managed inventory encoding.", ex); }
        if (!text.EndsWith('\n') || text.Contains('\r')) throw new InvalidDataException("Noncanonical managed inventory line endings.");
        var lines = text[..^1].Split('\n');
        if (lines.Length is < 1 or > MaxFiles) throw new InvalidDataException("Invalid managed inventory count.");
        var entries = new List<ManagedPayloadEntry>(lines.Length);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); string? previous = null;
        foreach (string line in lines)
        {
            if (line.Length < 67 || line[64] != ' ' || line[65] != ' ') throw new InvalidDataException("Invalid managed inventory record.");
            string hash=line[..64], path=line[66..];
            if (!Digest.IsMatch(hash) || !SafeRelativePath(path) || (path.Equals(FileName,StringComparison.OrdinalIgnoreCase) || path.Equals(HelperFileName,StringComparison.OrdinalIgnoreCase)) ||
                !names.Add(path) || (previous is not null && StringComparer.Ordinal.Compare(previous,path)>=0))
                throw new InvalidDataException("Noncanonical or duplicate managed inventory path.");
            entries.Add(new(path,hash)); previous=path;
        }
        return entries.AsReadOnly();
    }
    /// <summary>Observed hashes must come from the trusted protected local probe,
    /// never from a caller's request. The only approved extra names are the exact
    /// installer-generated uninstaller trio for the verified registration, if
    /// independently identified by the probe. No arbitrary ignore lists.</summary>
    public static bool VerifyObserved(IReadOnlyList<ManagedPayloadEntry> expected, IEnumerable<ManagedPayloadEntry> observed,
        string expectedInventorySha256, string? verifiedUninstallerStem = null, ManagedInventoryKind kind = ManagedInventoryKind.App)
    {
        if (kind is not (ManagedInventoryKind.App or ManagedInventoryKind.Helper) || kind == ManagedInventoryKind.Helper && verifiedUninstallerStem is not null) return false;
        if (expected.Count is < 1 or > MaxFiles || !Digest.IsMatch(expectedInventorySha256)) return false;
        if (verifiedUninstallerStem is not null && !Regex.IsMatch(verifiedUninstallerStem,@"\Aunins[0-9]{3}\z",RegexOptions.CultureInvariant)) return false;
        var allowedExtras=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (verifiedUninstallerStem is not null)
            foreach(string suffix in new[]{".exe",".dat",".msg"}) allowedExtras.Add(verifiedUninstallerStem+suffix);
        var actual=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in observed)
        {
            if (actual.Count>=MaxFiles+4 || !SafeRelativePath(item.RelativePath) || !Digest.IsMatch(item.Sha256) ||
                !actual.TryAdd(item.RelativePath,item.Sha256)) return false;
        }
        if (!actual.Remove(FileNameFor(kind),out string? inventoryHash) || inventoryHash!=expectedInventorySha256) return false;
        foreach (var entry in expected)
            if (!actual.Remove(entry.RelativePath,out string? hash) || hash!=entry.Sha256) return false;
        if (verifiedUninstallerStem is not null &&
            (!actual.ContainsKey(verifiedUninstallerStem+".exe") || !actual.ContainsKey(verifiedUninstallerStem+".dat"))) return false;
        return actual.Keys.All(allowedExtras.Contains);
    }
}
