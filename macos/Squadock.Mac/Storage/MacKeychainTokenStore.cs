// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using SquadDock.Core.Psn;
using SquadDock.Core.Storage;

namespace Squadock.Mac.Storage;

// Production construction is deliberately deferred until the signed-in
// composition root is ready. This adapter has no plaintext file fallback.
internal sealed class MacKeychainTokenStore : ITokenStore
{
    private const int MaxBytes = 64 * 1024;
    private const int ItemNotFound = -25300;
    private readonly int _testing;
    private readonly object _gate = new();

    internal MacKeychainTokenStore(bool testing = false) => _testing = testing ? 1 : 0;

    public void Save(PsnTokens tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(tokens);
        try
        {
            if (bytes.Length == 0 || bytes.Length > MaxBytes)
                throw new InvalidOperationException("Keychain item exceeds supported size.");
            lock (_gate) Check(Native.Save(_testing, bytes, (uint)bytes.Length));
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public PsnTokens? Load()
    {
        byte[] bytes = new byte[MaxBytes];
        try
        {
            lock (_gate)
            {
                int status = Native.Load(_testing, bytes, (uint)bytes.Length, out uint size);
                if (status == ItemNotFound) return null;
                Check(status);
                if (size == 0 || size > MaxBytes) return null;
                try
                {
                    var value = JsonSerializer.Deserialize<PsnTokens>(bytes.AsSpan(0, (int)size));
                    return string.IsNullOrWhiteSpace(value?.AccessToken) ? null : value;
                }
                catch (JsonException) { return null; }
            }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Clear()
    {
        lock (_gate) Check(Native.Clear(_testing));
    }

    private static void Check(int status)
    {
        if (status != 0)
            throw new InvalidOperationException($"Keychain operation failed (OSStatus {status}).");
    }

    private static class Native
    {
        private const string Library = "libsquadock_macos_storage.dylib";
        [DllImport(Library, EntryPoint = "squadock_keychain_save")]
        internal static extern int Save(int testing, [In] byte[] bytes, uint length);
        [DllImport(Library, EntryPoint = "squadock_keychain_load")]
        internal static extern int Load(int testing, [Out] byte[] bytes, uint capacity, out uint length);
        [DllImport(Library, EntryPoint = "squadock_keychain_clear")]
        internal static extern int Clear(int testing);
    }
}
