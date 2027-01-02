// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Storage;
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Storage;

public sealed class LocalDataPathsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Squadock-storage-test-" + Guid.NewGuid().ToString("N"));
    private string Old => Path.Combine(_root, "SquadDock");
    private string New => Path.Combine(_root, "Squadock");
    private const string Archive = "diagnostics-202701020000000000000-0123456789abcdef0123456789abcdef.zip";
    public LocalDataPathsTests() { Directory.CreateDirectory(_root); }
    private static void Put(string path, string value) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, value); }
    [Fact]
    public void FreshPathUsesOneD()
    {
        var paths = LocalDataPaths.Prepare(_root);
        Assert.Equal(Path.Combine(New, "action-history.json"), paths.History);
        Assert.Equal(Path.Combine(New, "Diagnostics"), paths.Diagnostics);
        Assert.Equal(Path.Combine(New, "startup-update-check"), paths.UpdatePreference);
        Assert.Equal(Path.Combine(New, "beta-updates-opt-in"), paths.BetaUpdatePreferencePath);
        Assert.False(new BetaUpdatePreference(paths.BetaUpdatePreferencePath, true).Enabled);
        Assert.False(paths.ReviewLegacy); Assert.False(paths.StorageDisabled);
    }
    [Fact]
    public void MovesKnownDataWithoutTouchingUnknownOrTokenBlob()
    {
        var history = new LocalActionHistory(Path.Combine(Old, "action-history.json")); history.Add(HistoryAction.Login, HistoryResult.Succeeded);
        Assert.True(new UpdatePreference(Path.Combine(Old, "startup-update-check")).TrySet(true));
        Put(Path.Combine(Old, "Diagnostics", "diagnostics.jsonl"), "synthetic diagnostic"); Put(Path.Combine(Old, "Diagnostics", Archive), "synthetic archive bytes");
        Put(Path.Combine(Old, "Diagnostics", "writer.lock"), "do not migrate"); Put(Path.Combine(Old, "tokens.bin"), "synthetic opaque fixture"); Put(Path.Combine(Old, "unrelated.txt"), "preserve me");
        var paths = LocalDataPaths.Prepare(_root); Assert.False(paths.ReviewLegacy);
        Assert.Single(new LocalActionHistory(paths.History).Entries); Assert.True(new UpdatePreference(paths.UpdatePreference).Enabled);
        Assert.Equal("synthetic diagnostic", File.ReadAllText(Path.Combine(paths.Diagnostics!, "diagnostics.jsonl"))); Assert.True(File.Exists(Path.Combine(paths.Diagnostics!, Archive)));
        Assert.False(File.Exists(Path.Combine(Old, "action-history.json"))); Assert.True(File.Exists(Path.Combine(Old, "Diagnostics", "writer.lock")));
        Assert.Equal("synthetic opaque fixture", File.ReadAllText(Path.Combine(Old, "tokens.bin"))); Assert.True(File.Exists(Path.Combine(Old, "unrelated.txt"))); Assert.False(File.Exists(Path.Combine(New, "tokens.bin")));
    }
    [Fact]
    public void ConflictPreservesBothAndDoesNotReimportOptInAfterOptOut()
    {
        Put(Path.Combine(Old, "action-history.json"), "old"); Put(Path.Combine(New, "action-history.json"), "new");
        Put(Path.Combine(Old, "Diagnostics", "diagnostics.jsonl"), "old"); Put(Path.Combine(New, "Diagnostics", "diagnostics.jsonl"), "new");
        Assert.True(new UpdatePreference(Path.Combine(Old, "startup-update-check")).TrySet(true)); Assert.True(new UpdatePreference(Path.Combine(New, "startup-update-check")).TrySet(true));
        var paths = LocalDataPaths.Prepare(_root); Assert.True(paths.ReviewLegacy); Assert.False(paths.StorageDisabled);
        Assert.Equal("old", File.ReadAllText(Path.Combine(Old, "action-history.json"))); Assert.Equal("new", File.ReadAllText(paths.History!));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Old, "Diagnostics", "diagnostics.jsonl"))); Assert.True(new UpdatePreference(paths.UpdatePreference).TrySet(false));
        paths = LocalDataPaths.Prepare(_root); Assert.True(paths.ReviewLegacy); Assert.False(new UpdatePreference(paths.UpdatePreference).Enabled); Assert.True(new UpdatePreference(Path.Combine(Old, "startup-update-check")).Enabled);
    }
    [Fact]
    public void UnsafeDestinationDisablesPersistenceAndDoesNotMoveLegacy()
    {
        Put(Path.Combine(Old, "action-history.json"), "old"); Directory.CreateDirectory(Path.Combine(New, "action-history.json"));
        var paths = LocalDataPaths.Prepare(_root); Assert.True(paths.StorageDisabled); Assert.Null(paths.History); Assert.Equal("old", File.ReadAllText(Path.Combine(Old, "action-history.json")));
        var history = new LocalActionHistory(paths.History); history.Add(HistoryAction.Login, HistoryResult.Started); Assert.Single(history.Entries); Assert.False(history.StorageAvailable);
        var diag = new LocalDiagnostics(paths.Diagnostics); diag.SetEnabled(true); Assert.False(diag.StorageAvailable); Assert.False(diag.Clear()); Assert.False(new UpdatePreference(paths.UpdatePreference).TrySet(true));
    }
    [Fact]
    public void BetaOptInIsNeverMigratedFromPreviousBrandOrReadOnlyStartupMarker()
    {
        Directory.CreateDirectory(Old);
        File.WriteAllBytes(Path.Combine(Old, "beta-updates-opt-in"), [1]);
        Assert.True(new UpdatePreference(Path.Combine(Old, "startup-update-check")).TrySet(true));
        var paths = LocalDataPaths.Prepare(_root);
        Assert.True(new UpdatePreference(paths.UpdatePreference).Enabled);
        Assert.False(new BetaUpdatePreference(paths.BetaUpdatePreferencePath, true).Enabled);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(Old, "beta-updates-opt-in")));
        Assert.False(File.Exists(paths.BetaUpdatePreferencePath));
        Assert.False(paths.ReviewLegacy);
    }
    [Fact]
    public void UnsafeBetaPreferenceDoesNotDisableOtherStorageOrReadOnlyUpdates()
    {
        Directory.CreateDirectory(Path.Combine(New, "beta-updates-opt-in"));
        var paths = LocalDataPaths.Prepare(_root);
        Assert.Null(paths.BetaUpdatePreferencePath);
        Assert.False(paths.StorageDisabled);
        Assert.NotNull(paths.History);
        Assert.True(new UpdatePreference(paths.UpdatePreference).Enabled);
        paths = LocalDataPaths.Prepare(_root);
        Assert.Null(paths.BetaUpdatePreferencePath);
        Assert.True(new UpdatePreference(paths.UpdatePreference).Enabled);
    }
    [Fact]
    public void LegacyReparsePointNeverFollowed()
    {
        if (OperatingSystem.IsWindows()) return; // Windows CI may lack symlink privilege; Linux tests exercise actual link.
        string outside = Path.Combine(_root, "outside"); Put(Path.Combine(outside, "action-history.json"), "do not read/move"); Directory.CreateSymbolicLink(Old, outside);
        var paths = LocalDataPaths.Prepare(_root); Assert.True(paths.ReviewLegacy); Assert.False(paths.StorageDisabled); Assert.False(File.Exists(paths.History)); Assert.Equal("do not read/move", File.ReadAllText(Path.Combine(outside, "action-history.json")));
    }
    public void Dispose() => Directory.Delete(_root, true);
}
