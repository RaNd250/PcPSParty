// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using SquadDock.Core.Storage;

namespace SquadDock.Windows.Storage;

/// <summary>
/// Real encryption for <see cref="FileTokenStore"/>: Windows DPAPI scoped to
/// the current user (<see cref="DataProtectionScope.CurrentUser"/>), so the
/// encrypted file can only be decrypted by the same Windows user account
/// that wrote it, on the same machine. No additional entropy is supplied:
/// DPAPI's own per-user master key already ties the ciphertext to this
/// account, and adding a fixed entropy constant here would not meaningfully
/// raise the bar (it would have to live in source, next to the ciphertext it
/// "protects"). <see cref="ProtectedData.Unprotect"/> throws
/// <see cref="CryptographicException"/> for corrupt, truncated or
/// foreign-user/foreign-machine data; <see cref="FileTokenStore"/> treats
/// that as "cannot be decrypted" and returns a signed-out state.
/// </summary>
public sealed class DpapiDataProtector : IDataProtector
{
    public byte[] Protect(byte[] plaintext) =>
        ProtectedData.Protect(plaintext, optionalEntropy: null, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] protectedBytes) =>
        ProtectedData.Unprotect(protectedBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
}
