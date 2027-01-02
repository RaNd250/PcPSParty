// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Updates;

public sealed class UpdatePreference(string? path)
{
    // On by default with a safe existing app-data directory. Persist both choices:
    // 0 is an explicit opt-out, 1 opt-in; unreadable/malformed/unsafe data fails closed.
    public bool Enabled
    {
        get
        {
            if (path is null) return false;
            try
            {
                using var f = File.OpenRead(path);
                return f.Length == 1 && f.ReadByte() == 1;
            }
            catch (FileNotFoundException)
            {
                return Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(path)));
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    public bool TrySet(bool enabled)
    {
        if (path is null) return !enabled;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, [enabled ? (byte)1 : (byte)0]);
                File.Move(temp, path, overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            using var f = File.OpenRead(path);
            return f.Length == 1 && f.ReadByte() == (enabled ? 1 : 0);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
