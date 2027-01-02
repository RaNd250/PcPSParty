// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class UpdatePreferenceTests
{
    [Fact]
    public void DefaultsOnPersistsExplicitOptOutAndCanReenable()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "update-preference");
        try
        {
            Assert.False(new UpdatePreference(path).Enabled); // missing/unsafe directory
            Directory.CreateDirectory(directory);
            Assert.True(new UpdatePreference(path).Enabled); // safe app directory, missing preference
            Assert.True(new UpdatePreference(path).TrySet(false));
            Assert.Equal(new byte[] { 0 }, File.ReadAllBytes(path));
            Assert.False(new UpdatePreference(path).Enabled); // reopen persists opt-out
            Assert.True(new UpdatePreference(path).TrySet(true));
            Assert.True(new UpdatePreference(path).Enabled);
            File.WriteAllBytes(path, [1, 0]);
            Assert.False(new UpdatePreference(path).Enabled);
            Assert.True(new UpdatePreference(path).TrySet(false));
            Assert.False(new UpdatePreference(path).Enabled);
            Assert.False(new UpdatePreference(null).Enabled);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(UpdateStatus.NoStableRelease, "No stable release")]
    [InlineData(UpdateStatus.UpToDate, "up to date")]
    [InlineData(UpdateStatus.NewReleaseWithoutInstaller, "no eligible update installer")]
    [InlineData(UpdateStatus.NewReleaseWithInstaller, "Signing approval is required")]
    public void StatusNeverClaimsAnInstallerIsTrusted(UpdateStatus status, string expected)
    {
        var result = new UpdateCheck(status, new Version(2027, 1, 8, 0), null);
        Assert.Contains(expected, result.Message);
    }
}
