// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;

namespace SquadDock.Core.Updates;

/// <summary>Facts read by the trusted bootstrap from its protected installation
/// state. Never deserialize this record from caller-controlled update input.</summary>
public sealed record ProtectedBetaInstallState(string Version, long SerialFloor, bool BetaUpdatesOptedIn,
    BetaHelperIdentity HelperIdentity);

/// <summary>Independent no-network verification/copy foundation. Caller supplies a
/// verifier initialized from installed pinned key, a protected state reader, and
/// already-open input bytes. No file paths or execution permit cross this API.</summary>
public static class ProtectedBetaStaging
{
    public static SignedBetaManifest VerifyCurrent(SignedBetaUpdate verifier,
        ReadOnlySpan<byte> manifest, ReadOnlySpan<byte> signature, BetaReleaseIdentity expected,
        Func<ProtectedBetaInstallState> readProtectedState)
    {
        var state = readProtectedState();
        if (!state.BetaUpdatesOptedIn) throw new InvalidOperationException("Beta updates not authorized.");
        if (state.HelperIdentity is null || state.HelperIdentity != verifier.EnrolledHelperIdentity)
            throw new CryptographicException("Protected enrolled helper identity changed; manual bootstrap required.");
        return verifier.Verify(manifest, signature, expected, state.Version, state.SerialFloor);
    }

    public static async Task<SignedBetaManifest> VerifyCopyAndReverifyAsync(SignedBetaUpdate verifier,
        ReadOnlyMemory<byte> manifest, ReadOnlyMemory<byte> signature, BetaReleaseIdentity expected,
        Func<ProtectedBetaInstallState> readProtectedState, Stream source, Stream destination,
        CancellationToken ct = default)
    {
        if (ReferenceEquals(source, destination) || !source.CanRead || !destination.CanRead ||
            !destination.CanWrite || !destination.CanSeek || destination.Position != 0 || destination.Length != 0)
            throw new InvalidOperationException("A fresh exclusive destination and separate input are required.");
        if (manifest.Length is < 1 or > SignedBetaUpdate.MaxManifestBytes || signature.Length is < 1 or > SignedBetaUpdate.MaxSignatureBytes)
            throw new InvalidDataException("Invalid signed beta input bounds.");
        // Own the authenticated inputs and never trust a previously parsed record.
        byte[] manifestSnapshot = manifest.ToArray(), signatureSnapshot = signature.ToArray();
        var verified = VerifyCurrent(verifier, manifestSnapshot, signatureSnapshot, expected, readProtectedState);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromMinutes(10));
        var token = lifetime.Token;
        try
        {
            var buffer = new byte[65536];
            long remaining = verified.Installer.Size;
            while (remaining > 0)
            {
                int read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), token).ConfigureAwait(false);
                if (read <= 0) throw new InvalidDataException("Incomplete beta installer input.");
                await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                remaining -= read;
            }
            // Detect any trailing bytes; do not silently truncate caller input.
            if (await source.ReadAsync(buffer.AsMemory(0, 1), token).ConfigureAwait(false) != 0)
                throw new InvalidDataException("Beta installer exceeds signed size.");
            await destination.FlushAsync(token).ConfigureAwait(false);
            if (destination.Length != verified.Installer.Size) throw new InvalidDataException("Copied beta installer length mismatch.");
            destination.Position = 0;
            byte[] actual = await SHA256.HashDataAsync(destination, token).ConfigureAwait(false);
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(verified.Sha256), actual))
                throw new CryptographicException("Copied beta installer hash mismatch.");
            // Re-read the protected state and reverify the original signed bytes,
            // including expiry, release/source identity, newer version and serial.
            var final = VerifyCurrent(verifier, manifestSnapshot, signatureSnapshot, expected, readProtectedState);
            if (final != verified) throw new CryptographicException("Beta manifest changed during verification.");
            token.ThrowIfCancellationRequested();
            destination.Position = 0;
            return final;
        }
        catch
        {
            // Caller must discard the protected candidate on every failure, even
            // if the backing stream refuses cleanup.
            try { destination.SetLength(0); destination.Position = 0; } catch (IOException) { }
            throw;
        }
    }
}
