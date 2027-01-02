// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;

namespace SquadDock.Core.Updates;

/// <summary>Exact pending/recovery package verification helpers. They never
/// accept a previously parsed record as proof and cannot launch or stage a file.
/// The trusted bootstrap supplies its installed pinned key and journal snapshot,
/// not a key/state from caller IPC. Re-read state under maintenance lock before
/// any future execution; historical validation is not general downgrade trust.</summary>
public static class BetaJournalPackageVerification
{
    private static void VerifyPin(BetaJournalState state, ReadOnlySpan<byte> installedPinnedSpki)
    {
        BetaInstallJournal.Validate(state);
        if (installedPinnedSpki.Length is < 1 or > 2048 || JournalArtifact.Digest(installedPinnedSpki) != state.PinnedKeySha256)
            throw new CryptographicException("Installed release key does not match the protected journal.");
    }

    public static JournalArtifact ReverifyPendingTarget(BetaJournalState state, ReadOnlySpan<byte> installedPinnedSpki,
        ReadOnlySpan<byte> originalManifest, ReadOnlySpan<byte> originalSignature, BetaReleaseIdentity expected,
        string independentlyVerifiedClosureSha256)
    {
        if (installedPinnedSpki.Length is < 1 or > 2048) throw new CryptographicException("Invalid installed release key.");
        byte[] pinned = installedPinnedSpki.ToArray();
        VerifyPin(state, pinned);
        if (!state.OptedIn || state.Transaction is not { Phase: BetaJournalPhase.Staged or BetaJournalPhase.Installing } tx ||
            originalManifest.Length is < 1 or > SignedBetaUpdate.MaxManifestBytes || originalSignature.Length is < 1 or > SignedBetaUpdate.MaxSignatureBytes)
            throw new InvalidOperationException("No exact pending target to reverify.");
        byte[] manifest = originalManifest.ToArray(), signature = originalSignature.ToArray();
        using var verifier = new SignedBetaUpdate(pinned,new BetaHelperIdentity(state.HelperProtocol,state.HelperClosureSha256));
        // Stage consumed the target's serial. Permit re-verification of only that
        // pending identity by using its exact protected predecessor floor, never
        // a caller-supplied lowered floor. Every signed field and digest below
        // must match the recorded target; normal discovery still uses SerialFloor.
        var verified = verifier.Verify(manifest, signature, expected, tx.Previous.Version, checked(tx.Target.Serial - 1));
        var artifact = JournalArtifact.FromVerified(verified, manifest, signature, independentlyVerifiedClosureSha256);
        if (artifact != tx.Target) throw new CryptographicException("Reverified target differs from the protected pending identity.");
        return artifact;
    }

    public static async Task<JournalArtifact> VerifyRecordedRecoveryAsync(BetaJournalState state,
        ReadOnlyMemory<byte> installedPinnedSpki, ReadOnlyMemory<byte> originalManifest, ReadOnlyMemory<byte> originalSignature,
        Stream recoveryBytes, CancellationToken ct = default)
    {
        VerifyPin(state, installedPinnedSpki.Span);
        if (state.Transaction is not { Phase: BetaJournalPhase.Installing or BetaJournalPhase.VerifiedInstalled or BetaJournalPhase.RollbackRecovery } tx)
            throw new InvalidOperationException("No authenticated historical recovery package is authorized by the pending transaction.");
        return await VerifyExactRecordedBytesAsync(state,tx.Previous,installedPinnedSpki,originalManifest,originalSignature,recoveryBytes,ct).ConfigureAwait(false);
    }

    /// <summary>Prove exact retained current material before future update. No execution authorization.</summary>
    public static Task<JournalArtifact> VerifyRetainedPreviousAsync(BetaJournalState state,
        ReadOnlyMemory<byte> installedPinnedSpki,ReadOnlyMemory<byte> originalManifest,ReadOnlyMemory<byte> originalSignature,
        Stream retainedBytes,CancellationToken ct=default)
    {
        VerifyPin(state,installedPinnedSpki.Span);
        return VerifyExactRecordedBytesAsync(state,state.Transaction?.Previous??state.Current,installedPinnedSpki,originalManifest,originalSignature,retainedBytes,ct);
    }

    /// <summary>Prove exact pending target retained as future recovery material. Requires still-valid signed release.</summary>
    public static async Task<JournalArtifact> VerifyRetainedTargetAsync(BetaJournalState state,ReadOnlyMemory<byte> installedPinnedSpki,
        ReadOnlyMemory<byte> originalManifest,ReadOnlyMemory<byte> originalSignature,BetaReleaseIdentity expected,Stream retainedBytes,CancellationToken ct=default)
    {
        // A durably VerifiedInstalled target already passed exact installation
        // health. Keep reauthenticating its retained bytes under that exact
        // record before finalization, not reopening the normal newer-release gate.
        JournalArtifact artifact=state.Transaction is {Phase:BetaJournalPhase.VerifiedInstalled} tx
            ? tx.Target : ReverifyPendingTarget(state,installedPinnedSpki.Span,originalManifest.Span,originalSignature.Span,expected,state.Transaction?.Target.PayloadClosureSha256??string.Empty);
        return await VerifyExactRecordedBytesAsync(state,artifact,installedPinnedSpki,originalManifest,originalSignature,retainedBytes,ct).ConfigureAwait(false);
    }

    private static async Task<JournalArtifact> VerifyExactRecordedBytesAsync(BetaJournalState state,JournalArtifact prior,
        ReadOnlyMemory<byte> installedPinnedSpki,ReadOnlyMemory<byte> originalManifest,ReadOnlyMemory<byte> originalSignature,
        Stream recoveryBytes,CancellationToken ct)
    {
        VerifyPin(state,installedPinnedSpki.Span);
        if(!recoveryBytes.CanRead||originalManifest.Length is <1 or >SignedBetaUpdate.MaxManifestBytes||originalSignature.Length is <1 or >SignedBetaUpdate.MaxSignatureBytes)
            throw new InvalidOperationException("Invalid recorded retained package bounds.");
        byte[] manifest=originalManifest.ToArray(), signature=originalSignature.ToArray(), spki=installedPinnedSpki.ToArray();
        VerifyPin(state,spki);
        if (JournalArtifact.Digest(manifest) != prior.ManifestSha256 || JournalArtifact.Digest(signature) != prior.SignatureSha256)
            throw new CryptographicException("Recovery metadata differs from the exact previously installed recorded identity.");
        // Reauthenticate the EXACT historical signed bytes recorded during the
        // previous verified installation. No parsing/acceptance of an arbitrary
        // expired manifest; historical identity and hashes are already protected.
        using var key = RSA.Create();
        key.ImportSubjectPublicKeyInfo(spki, out int consumed);
        if (consumed != spki.Length || key.KeySize is < 3072 or > 8192 || signature.Length != key.KeySize / 8 ||
            !key.VerifyData(manifest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
            throw new CryptographicException("Recovery manifest signature is untrusted.");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromMinutes(10));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536]; long remaining = prior.InstallerSize;
        while (remaining > 0)
        {
            int read = await recoveryBytes.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), lifetime.Token).ConfigureAwait(false);
            if (read <= 0) throw new InvalidDataException("Incomplete historical recovery package.");
            hash.AppendData(buffer.AsSpan(0, read)); remaining -= read;
        }
        if (await recoveryBytes.ReadAsync(buffer.AsMemory(0, 1), lifetime.Token).ConfigureAwait(false) != 0)
            throw new InvalidDataException("Historical package exceeds recorded size.");
        if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(prior.InstallerSha256), hash.GetHashAndReset()))
            throw new CryptographicException("Historical recovery package differs from the recorded installer.");
        lifetime.Token.ThrowIfCancellationRequested();
        return prior; // only this exact historical package; no execution permission
    }
}
