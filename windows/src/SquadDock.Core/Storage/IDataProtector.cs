// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Storage;

/// <summary>
/// Encrypts/decrypts an opaque byte blob for <see cref="FileTokenStore"/>.
/// This is the seam that keeps <see cref="FileTokenStore"/> itself
/// Windows-free and unit-testable on Linux: the real implementation
/// (SquadDock.Windows's DpapiDataProtector) wraps
/// System.Security.Cryptography.ProtectedData with DataProtectionScope.CurrentUser,
/// which is a Windows-only API unavailable to SquadDock.Core's plain net8.0 target.
/// </summary>
public interface IDataProtector
{
    /// <summary>Encrypts <paramref name="plaintext"/> for the current user.</summary>
    byte[] Protect(byte[] plaintext);

    /// <summary>
    /// Decrypts a blob previously returned by <see cref="Protect"/>. Implementations
    /// should throw on corrupt or foreign-user data (the real DPAPI-backed
    /// implementation's <c>ProtectedData.Unprotect</c> throws
    /// <see cref="System.Security.Cryptography.CryptographicException"/>);
    /// <see cref="FileTokenStore"/> treats any exception here as "cannot be
    /// decrypted" and returns a signed-out state rather than crashing.
    /// </summary>
    byte[] Unprotect(byte[] protectedBytes);
}
