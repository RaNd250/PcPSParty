// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.SquadBridge;
using Xunit;

namespace SquadDock.Core.Tests.SquadBridge;

/// <summary>
/// Offline coverage for <see cref="SquadBridgeLibraryResolver"/>'s filename
/// selection: no native DLL is loaded or even required to exist on disk here.
/// </summary>
public class SquadBridgeLibraryResolverTests
{
    [Fact]
    public void GetCandidateFileNames_ReturnsUnprefixedNameFirst_ThenLibPrefixedName()
    {
        IReadOnlyList<string> candidates =
            SquadBridgeLibraryResolver.GetCandidateFileNames("squaddock_party_bridge_shared");

        Assert.Equal(
            new[] { "squaddock_party_bridge_shared.dll", "libsquaddock_party_bridge_shared.dll" },
            candidates);
    }

    [Fact]
    public void GetCandidateFileNames_WorksForAnyLibraryName()
    {
        IReadOnlyList<string> candidates = SquadBridgeLibraryResolver.GetCandidateFileNames("example");

        Assert.Equal(new[] { "example.dll", "libexample.dll" }, candidates);
    }

    [Fact]
    public void Resolve_ForADifferentLibraryName_ReturnsZeroWithoutProbingTheFileSystem()
    {
        IntPtr handle = SquadBridgeLibraryResolver.Resolve("some_other_library", typeof(SquadBridgeNative).Assembly, null);

        Assert.Equal(IntPtr.Zero, handle);
    }

    [Fact]
    public void GetCandidateAbsolutePaths_CombinesBaseDirectoryWithEachCandidateFileName()
    {
        IReadOnlyList<string> paths =
            SquadBridgeLibraryResolver.GetCandidateAbsolutePaths("squaddock_party_bridge_shared");

        Assert.Equal(
            new[]
            {
                Path.Combine(AppContext.BaseDirectory, "squaddock_party_bridge_shared.dll"),
                Path.Combine(AppContext.BaseDirectory, "libsquaddock_party_bridge_shared.dll"),
            },
            paths);
    }

    [Fact]
    public void GetCandidateAbsolutePaths_AlwaysReturnsRootedPaths()
    {
        IReadOnlyList<string> paths = SquadBridgeLibraryResolver.GetCandidateAbsolutePaths("example");

        Assert.All(paths, p => Assert.True(Path.IsPathRooted(p)));
    }
}
