// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Updates;

public sealed class UpdatePreference(string? path)
{
    // Missing, unreadable or malformed preference always means opt-out.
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
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    public bool TrySet(bool enabled)
    {
        if (path is null) return !enabled;
        try
        {
            if (!enabled)
            {
                File.Delete(path);
                return !File.Exists(path);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, [1]);
                File.Move(temp, path, overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return Enabled;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
