// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using SquadDock.Core.Updates;

namespace SquadDock.Core.Storage;

/// <summary>One-time migration of known non-secret local files. Never follows reparse points,
/// overwrites a destination, or touches credential blobs/unknown files.</summary>
public sealed record LocalDataPaths(string? History, string? Diagnostics, string? UpdatePreference, bool ReviewLegacy, bool StorageDisabled)
{
    // No earlier beta automatic update opt-in was released. Never import an
    // old-brand or read-only startup-check marker as consent for this feature.
    public string? BetaUpdatePreferencePath { get; init; }
    private static string? BetaPreferencePath(string current)
    {
        string path = Path.Combine(current, "beta-updates-opt-in");
        return new BetaUpdatePreference(path).StorageAvailable ? path : null;
    }
    private const string Marker = "storage-migration-v1.done";
    private static readonly Regex Archive = new(@"\Adiagnostics-[0-9]{21}-[0-9a-f]{32}\.zip\z", RegexOptions.CultureInvariant);
    private static readonly Regex TempArchive = new(@"\Adiagnostics-[0-9]{21}-[0-9a-f]{32}\.zip\.tmp\z", RegexOptions.CultureInvariant);

    public static LocalDataPaths Prepare(string localAppData)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(localAppData) || !Directory.Exists(localAppData) || !OrdinaryDirectory(localAppData)) return Disabled();
            string previous = Path.Combine(localAppData, "SquadDock"), current = Path.Combine(localAppData, "Squadock");
            string history = Path.Combine(current, "action-history.json"), preference = Path.Combine(current, "startup-update-check");
            string diagnostics = Path.Combine(current, "Diagnostics"), marker = Path.Combine(current, Marker);
            if (!EnsureDirectory(current) || !EnsureDirectory(diagnostics) || !OrdinaryFileOrAbsent(history) ||
                !OrdinaryFileOrAbsent(history + ".tmp") || !OrdinaryFileOrAbsent(preference) || !OrdinaryFileOrAbsent(marker) ||
                !SafeDiagnostics(diagnostics)) return Disabled();
            // Marker prevents reimporting a previously conflicted legacy opt-in after the new user opts out.
            if (File.Exists(marker))
            {
                bool review = new FileInfo(marker).Length != 8 || File.ReadAllText(marker) != "complete";
                return new(history, diagnostics, preference, review, false) { BetaUpdatePreferencePath = BetaPreferencePath(current) };
            }
            bool safe = true;
            if (Attributes(previous) is not null)
            {
                if (!OrdinaryDirectory(previous)) safe = false;
                else
                {
                    safe &= MoveKnown(Path.Combine(previous, "action-history.json"), history);
                    safe &= MoveKnown(Path.Combine(previous, "startup-update-check"), preference);
                    safe &= MoveDiagnostics(Path.Combine(previous, "Diagnostics"), diagnostics);
                }
            }
            // Marker is intentionally create-new; concurrent launches cannot overwrite it.
            try
            {
                using var file = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                file.Write(System.Text.Encoding.ASCII.GetBytes(safe ? "complete" : "review"));
            }
            catch (IOException) { safe = false; }
            catch (UnauthorizedAccessException) { safe = false; }
            return new(history, diagnostics, preference, !safe, false) { BetaUpdatePreferencePath = BetaPreferencePath(current) };
        }
        catch (Exception) { return Disabled(); }
    }

    private static LocalDataPaths Disabled() => new(null, null, null, true, true);

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    private static bool OrdinaryDirectory(string path) => Attributes(path) is FileAttributes a &&
        (a & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;
    private static bool OrdinaryFileOrAbsent(string path) => Attributes(path) is not FileAttributes a ||
        (a & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
    private static bool EnsureDirectory(string path)
    {
        if (Attributes(path) is null) Directory.CreateDirectory(path);
        return OrdinaryDirectory(path);
    }
    private static bool MoveKnown(string source, string destination)
    {
        try
        {
            if (Attributes(source) is null) return true;
            if (!OrdinaryFileOrAbsent(source) || Attributes(destination) is not null) return false;
            File.Move(source, destination, overwrite: false);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
    private static bool KnownDiagnostic(string name) => name == "diagnostics.jsonl" || Archive.IsMatch(name);
    private static bool SafeDiagnostics(string directory) => Directory.EnumerateFileSystemEntries(directory)
        .Where(path => KnownDiagnostic(Path.GetFileName(path)) || Path.GetFileName(path) == "writer.lock" || TempArchive.IsMatch(Path.GetFileName(path)))
        .All(OrdinaryFileOrAbsent);
    private static bool MoveDiagnostics(string source, string destination)
    {
        if (Attributes(source) is null) return true;
        if (!OrdinaryDirectory(source)) return false;
        var files = Directory.EnumerateFileSystemEntries(source).Where(path => KnownDiagnostic(Path.GetFileName(path))).ToArray();
        if (files.Length == 0) return true;
        // Never mix archive sets where normal bounded retention could delete older logs.
        if (files.Count(path => Archive.IsMatch(Path.GetFileName(path))) > LocalDiagnostics.MaxArchives ||
            files.Any(path => !OrdinaryFileOrAbsent(path)) || Directory.EnumerateFileSystemEntries(destination).Any(path => KnownDiagnostic(Path.GetFileName(path)))) return false;
        bool safe = true;
        foreach (string file in files) safe &= MoveKnown(file, Path.Combine(destination, Path.GetFileName(file)));
        return safe;
    }
}
