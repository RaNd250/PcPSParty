// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;

namespace SquadDock.Core.Updates;

public enum BetaUpdateBootstrapState
{
    MissingTrustedKey,
    ProtectedHelperUnavailable,
    PreferenceStorageUnavailable,
    Ready
}

/// <summary>Side-effect-free policy for exposing an opt-in. The caller must
/// provide a pin compiled into trusted installed code and independently proven
/// protected-helper readiness, never values from release metadata, environment,
/// registry settings, or a marker. A Ready result does not authorize execution;
/// the future elevated helper must reverify the signed manifest and installer.</summary>
public static class BetaUpdateBootstrapPolicy
{
    public static BetaUpdateBootstrapState Evaluate(ReadOnlySpan<byte> compiledPublicKeySpki,
        bool protectedHelperReady, bool preferenceStorageAvailable)
    {
        if (!ValidCompiledKey(compiledPublicKeySpki)) return BetaUpdateBootstrapState.MissingTrustedKey;
        if (!protectedHelperReady) return BetaUpdateBootstrapState.ProtectedHelperUnavailable;
        if (!preferenceStorageAvailable) return BetaUpdateBootstrapState.PreferenceStorageUnavailable;
        return BetaUpdateBootstrapState.Ready;
    }

    private static bool ValidCompiledKey(ReadOnlySpan<byte> spki)
    {
        if (spki.Length is < 1 or > 2048) return false;
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(spki, out int consumed);
            return consumed == spki.Length && rsa.KeySize is >= 3072 and <= 8192 &&
                CryptographicOperations.FixedTimeEquals(spki, rsa.ExportSubjectPublicKeyInfo());
        }
        catch (CryptographicException) { return false; }
    }
}
