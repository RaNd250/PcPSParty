// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using SquadDock.Core.Psn;

namespace SquadDock.Core.Storage;

/// <summary>
/// File-backed <see cref="ITokenStore"/>: serializes <see cref="PsnTokens"/>
/// to JSON, encrypts it with an injected <see cref="IDataProtector"/> and
/// writes the result atomically to <paramref name="path"/> via a
/// temp-file-plus-rename so a crash mid-write cannot leave a truncated file.
/// Plaintext tokens are never written to disk: <see cref="Save"/> encrypts
/// before it touches the file system, and the in-memory plaintext byte array
/// is only ever passed to <see cref="IDataProtector.Protect"/>.
///
/// This class has no Windows dependency: the real encryption (DPAPI via
/// SquadDock.Windows's DpapiDataProtector, <see cref="IDataProtector"/>) is
/// injected, so this logic is fully unit-testable on Linux with a fake
/// protector (see SquadDock.Core.Tests/Storage/FileTokenStoreTests.cs).
///
/// A missing, corrupt, truncated or undecryptable file is treated as
/// "signed out" rather than an error: <see cref="Load"/> returns null in all
/// of those cases instead of throwing, matching <see cref="ITokenStore"/>'s
/// contract that a caller can always ask "am I signed in" without risking a
/// crash from a damaged or foreign-user token file.
/// </summary>
public sealed class FileTokenStore : ITokenStore
{
    private readonly string _path;
    private readonly IDataProtector _protector;
    private readonly object _gate = new();

    public FileTokenStore(string path, IDataProtector protector)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(protector);
        _path = path;
        _protector = protector;
    }

    public void Save(PsnTokens tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        byte[] plaintext = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(tokens));
        // Protect() runs before any file system access: a protector failure
        // (for example DPAPI refusing to encrypt) must never fall back to
        // writing the plaintext bytes below, so letting the exception
        // propagate here is the safe choice, not an oversight.
        byte[] protectedBytes = _protector.Protect(plaintext);
        lock (_gate)
        {
            WriteAtomic(protectedBytes);
        }
    }

    public PsnTokens? Load()
    {
        lock (_gate)
        {
            byte[] protectedBytes;
            try
            {
                if (!File.Exists(_path))
                {
                    return null;
                }
                protectedBytes = File.ReadAllBytes(_path);
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }

            byte[] plaintext;
            try
            {
                plaintext = _protector.Unprotect(protectedBytes);
            }
            catch (Exception)
            {
                // Corrupt, truncated or foreign-user data: signed out, not a crash.
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<PsnTokens>(plaintext);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            try
            {
                File.Delete(_path);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private void WriteAtomic(byte[] bytes)
    {
        string? directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        string tempPath = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(tempPath, bytes);
        File.Move(tempPath, _path, overwrite: true);
    }
}
