// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Updates;

/// <summary>Separate opt-in marker; never confers installer authorization. A
/// future trusted bootstrap must indicate enrolled key AND protected helper
/// readiness. Until then automatic beta staging stays disabled regardless of
/// marker contents. The caller supplies its app-owned, existing preference path.
/// No registry changes or automatic update are initiated here.</summary>
public sealed class BetaUpdatePreference(string? path, bool trustedBootstrapReady = false)
{
    public bool Enabled => trustedBootstrapReady && ReadEnabled();

    // Read-only readiness check. This path is user preference storage, never
    // evidence of trust, helper enrollment, or authorization to install.
    public bool StorageAvailable
    {
        get
        {
            try { return path is not null && SafeParent(path) && SafeFileIfPresent(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { return false; }
        }
    }

    private bool ReadEnabled()
    {
        try
        {
            if (path is null || !StorageAvailable || !File.Exists(path)) return false;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return stream.Length == 1 && stream.ReadByte() == 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    public bool TrySet(bool enabled)
    {
        if (enabled && !trustedBootstrapReady) return false;
        if (path is null) return !enabled;
        string? temporary = null;
        try
        {
            if (!StorageAvailable) return false;
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.WriteByte(enabled ? (byte)1 : (byte)0);
                stream.Flush(flushToDisk: true);
            }
            if (!StorageAvailable) return false;
            File.Move(temporary, path, overwrite: true);
            temporary = null;
            return ReadEnabled() == enabled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static bool SafeParent(string path)
    {
        // Accept only the app's normal absolute path, not relative/device/UNC
        // paths, or paths with lexical traversal through an unchecked ancestor.
        if (!Path.IsPathFullyQualified(path)) return false;
        string full = Path.GetFullPath(path);
        if (!string.Equals(path, full, StringComparison.Ordinal)) return false;
        if (OperatingSystem.IsWindows())
        {
            string? root = Path.GetPathRoot(full);
            if (root is null || root.Length != 3 || !char.IsAsciiLetter(root[0]) || root[1] != ':') return false;
        }
        var directory = new FileInfo(full).Directory;
        for (var parent = directory; parent is not null; parent = parent.Parent)
            if (!parent.Exists || (parent.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return directory is not null;
    }

    private static bool SafeFileIfPresent(string path)
    {
        try { return (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0; }
        catch (FileNotFoundException) { return true; }
    }
}
