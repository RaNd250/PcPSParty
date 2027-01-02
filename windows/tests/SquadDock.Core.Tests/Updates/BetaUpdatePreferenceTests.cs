// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class BetaUpdatePreferenceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "squadock-beta-preference-" + Guid.NewGuid().ToString("N"));
    private string Marker => Path.Combine(_directory, "beta-updates-opt-in");
    public BetaUpdatePreferenceTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public void MissingMarkerOrMissingTrustIsOffEvenWhenOrdinaryStartupChecksAreOn()
    {
        Assert.False(new BetaUpdatePreference(Marker).Enabled);
        Assert.False(new BetaUpdatePreference(Marker, true).Enabled);
        Assert.True(new UpdatePreference(Path.Combine(_directory, "startup-update-check")).Enabled);
        Assert.False(new BetaUpdatePreference(Marker).TrySet(true));
        Assert.False(File.Exists(Marker));
        File.WriteAllBytes(Marker, [1]);
        Assert.False(new BetaUpdatePreference(Marker).Enabled);
        Assert.True(new BetaUpdatePreference(Marker, true).Enabled);
    }

    [Fact]
    public void ExplicitOptInAndOutAreSeparateAndPersisted()
    {
        var preference = new BetaUpdatePreference(Marker, true);
        Assert.True(preference.TrySet(true));
        Assert.True(new BetaUpdatePreference(Marker, true).Enabled);
        Assert.False(new BetaUpdatePreference(Marker).Enabled);
        Assert.True(new BetaUpdatePreference(Marker, false).TrySet(false));
        Assert.False(preference.Enabled);
        Assert.Equal(new byte[] { 0 }, File.ReadAllBytes(Marker));
    }

    [Fact]
    public void InvalidOrUnavailableMarkerAlwaysFailsClosed()
    {
        foreach (byte[] bytes in new byte[][] { [], [2], [1, 0] })
        {
            File.WriteAllBytes(Marker, bytes);
            Assert.False(new BetaUpdatePreference(Marker, true).Enabled);
        }
        File.Delete(Marker);
        Directory.CreateDirectory(Marker);
        Assert.False(new BetaUpdatePreference(Marker, true).Enabled);
        Assert.False(new BetaUpdatePreference(Marker, true).TrySet(true));
        Assert.False(new BetaUpdatePreference(null, true).Enabled);
        Assert.False(new BetaUpdatePreference(Path.Combine(_directory, "missing", "marker"), true).TrySet(true));
    }

    [Fact]
    public void NonCanonicalOrReparsePreferencePathsAreUnavailable()
    {
        Assert.False(new BetaUpdatePreference("relative-marker", true).StorageAvailable);
        Assert.False(new BetaUpdatePreference(Path.Combine(_directory, "..", Path.GetFileName(_directory), "marker"), true).StorageAvailable);
        Assert.True(new BetaUpdatePreference(Marker, true).StorageAvailable);
        if (!OperatingSystem.IsWindows())
        {
            string target = Path.Combine(_directory, "outside");
            Directory.CreateDirectory(target);
            string link = Path.Combine(_directory, "link");
            Directory.CreateSymbolicLink(link, target);
            Assert.False(new BetaUpdatePreference(Path.Combine(link, "marker"), true).StorageAvailable);
            File.WriteAllBytes(Path.Combine(target, "marker"), [1]);
            File.CreateSymbolicLink(Marker, Path.Combine(target, "marker"));
            var unsafeMarker = new BetaUpdatePreference(Marker, true);
            Assert.False(unsafeMarker.StorageAvailable); Assert.False(unsafeMarker.Enabled);
            Assert.False(unsafeMarker.TrySet(false));
            Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(target, "marker")));
        }
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
