// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class BetaUpdateBootstrapPolicyTests
{
    [Fact]
    public void ReadinessRequiresCanonicalStrongPinHelperAndSafePreferenceStorage()
    {
        using var key = RSA.Create(3072);
        byte[] pin = key.ExportSubjectPublicKeyInfo();
        Assert.Equal(BetaUpdateBootstrapState.MissingTrustedKey, BetaUpdateBootstrapPolicy.Evaluate([], true, true));
        Assert.Equal(BetaUpdateBootstrapState.MissingTrustedKey, BetaUpdateBootstrapPolicy.Evaluate([1, 2, 3], true, true));
        Assert.Equal(BetaUpdateBootstrapState.MissingTrustedKey, BetaUpdateBootstrapPolicy.Evaluate([.. pin, 0], true, true));
        using var weak = RSA.Create(2048);
        Assert.Equal(BetaUpdateBootstrapState.MissingTrustedKey, BetaUpdateBootstrapPolicy.Evaluate(weak.ExportSubjectPublicKeyInfo(), true, true));
        Assert.Equal(BetaUpdateBootstrapState.ProtectedHelperUnavailable, BetaUpdateBootstrapPolicy.Evaluate(pin, false, true));
        Assert.Equal(BetaUpdateBootstrapState.PreferenceStorageUnavailable, BetaUpdateBootstrapPolicy.Evaluate(pin, true, false));
        Assert.Equal(BetaUpdateBootstrapState.Ready, BetaUpdateBootstrapPolicy.Evaluate(pin, true, true));
    }

    [Fact]
    public void ExistingMarkerDoesNotEnableAnyUnavailableBootstrap()
    {
        string directory = Path.Combine(Path.GetTempPath(), "squadock-beta-bootstrap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string marker = Path.Combine(directory, "beta-updates-opt-in");
            File.WriteAllBytes(marker, [1]);
            using var key = RSA.Create(3072);
            var pin = key.ExportSubjectPublicKeyInfo();
            foreach (var state in new[] {
                BetaUpdateBootstrapPolicy.Evaluate([], true, true),
                BetaUpdateBootstrapPolicy.Evaluate(pin, false, true),
                BetaUpdateBootstrapPolicy.Evaluate(pin, true, false) })
            {
                var preference = new BetaUpdatePreference(marker, state == BetaUpdateBootstrapState.Ready);
                Assert.False(preference.Enabled);
                Assert.False(preference.TrySet(true));
                Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(marker));
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
