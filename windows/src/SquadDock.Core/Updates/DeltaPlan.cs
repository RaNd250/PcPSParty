// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;

namespace SquadDock.Core.Updates;

// Pure planning only: neither input is a trust assertion. A future installer
// must authenticate both complete manifests and verify the actual on-disk files.
internal sealed record DeltaFile(string Path, long Size, string Sha256);
internal sealed record DeltaPlan(IReadOnlyList<DeltaFile> AddOrReplace,
    IReadOnlyList<DeltaFile> Remove, IReadOnlyList<DeltaFile> Unchanged)
{
    internal long PayloadBytes => AddOrReplace.Sum(f => f.Size);
}

internal static class DeltaPlanner
{
    private const int MaxFiles = 4096;
    private const long MaxFileBytes = 1024L * 1024 * 1024;
    private const long MaxTotalBytes = 4L * 1024 * 1024 * 1024;

    // No disk I/O, extraction, download, privilege escalation or execution.
    internal static DeltaPlan Create(IEnumerable<DeltaFile> previous, IEnumerable<DeltaFile> target)
    {
        var old = Index(previous);
        var next = Index(target);
        EnsureDirectorySpellings(old.Keys.Concat(next.Keys));
        var changes = new List<DeltaFile>();
        var removes = new List<DeltaFile>();
        var unchanged = new List<DeltaFile>();
        foreach (var f in next.Values.OrderBy(x => x.Path, StringComparer.Ordinal))
        {
            if (!old.TryGetValue(f.Path, out var before)) { changes.Add(f); continue; }
            if (f.Path != before.Path) throw new InvalidDataException("Case-only path changes require full repair.");
            if (f.Sha256 == before.Sha256)
            {
                if (f.Size != before.Size) throw new InvalidDataException("Identical digest with inconsistent size.");
                unchanged.Add(f);
            }
            else changes.Add(f);
        }
        foreach (var f in old.Values.OrderBy(x => x.Path, StringComparer.Ordinal))
            if (!next.ContainsKey(f.Path)) removes.Add(f);
        // File-to-directory transitions require full repair; never infer recursive deletion.
        foreach (var f in changes)
        {
            var segments = f.Path.Split('/');
            for (int i = 1; i < segments.Length; i++)
                if (old.ContainsKey(string.Join("/", segments.Take(i)))) throw new InvalidDataException("File-to-directory transition requires full repair.");
            if (old.Keys.Any(k => k.StartsWith(f.Path + "/", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Directory-to-file transition requires full repair.");
        }
        return new(changes.AsReadOnly(), removes.AsReadOnly(), unchanged.AsReadOnly());
    }

    private static Dictionary<string, DeltaFile> Index(IEnumerable<DeltaFile> entries)
    {
        var result = new Dictionary<string, DeltaFile>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var f in entries)
        {
            if (result.Count >= MaxFiles || f is null || !ValidRelativePath(f.Path)
                || f.Size < 0 || f.Size > MaxFileBytes || f.Sha256 is null
                || !Regex.IsMatch(f.Sha256, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant)
                || !result.TryAdd(f.Path, f))
                throw new InvalidDataException("Invalid or duplicate manifest inventory entry.");
            total += f.Size;
            if (total > MaxTotalBytes) throw new InvalidDataException("Manifest inventory exceeds size cap.");
        }
        if (result.Count == 0) throw new InvalidDataException("An inventory must not be empty.");
        foreach (var path in result.Keys)
        {
            var segments = path.Split('/');
            for (int i = 1; i < segments.Length; i++)
                if (result.ContainsKey(string.Join("/", segments.Take(i))))
                    throw new InvalidDataException("Conflicting file and directory inventory entries.");
        }
        return result;
    }

    private static void EnsureDirectorySpellings(IEnumerable<string> paths)
    {
        var directories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var segments = path.Split('/');
            for (int i = 1; i < segments.Length; i++)
            {
                var prefix = string.Join("/", segments.Take(i));
                if (!directories.TryAdd(prefix, prefix) && directories[prefix] != prefix)
                    throw new InvalidDataException("Incompatible directory spelling requires full repair.");
            }
        }
    }

    private static bool ValidRelativePath(string path)
    {
        // Canonical slash-delimited relative ASCII package names only. Refuse
        // alternative Windows spellings, ADS, devices, traversal and UNC paths.
        if (path is null || path.Length is 0 or > 200) return false;
        foreach (var segment in path.Split('/'))
        {
            if (segment.Length is 0 or > 100 || segment.StartsWith(' ') || segment.EndsWith(' ') ||
                segment.EndsWith('.') || !Regex.IsMatch(segment, @"\A[A-Za-z0-9_. +()-]+\z", RegexOptions.CultureInvariant))
                return false;
            var stem = segment.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
                Regex.IsMatch(stem, @"\A(?:COM|LPT)[0-9]\z", RegexOptions.CultureInvariant))
                return false;
        }
        return true;
    }
}
