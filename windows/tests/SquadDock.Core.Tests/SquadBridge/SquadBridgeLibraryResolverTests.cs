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

    [Fact]
    public void ResolveCore_OnWindows_WhenNeitherCandidateLoads_ThrowsDllNotFoundException()
    {
        bool AlwaysFail(string path, out IntPtr handle)
        {
            handle = IntPtr.Zero;
            return false;
        }

        Assert.Throws<DllNotFoundException>(() =>
            SquadBridgeLibraryResolver.ResolveCore(SquadBridgeNative.LibraryName, isWindows: true, AlwaysFail));
    }

    [Fact]
    public void ResolveCore_ForAnUnrelatedLibraryName_ReturnsZeroWithoutCallingTheLoadDelegate()
    {
        bool CalledUnexpectedly(string path, out IntPtr handle)
        {
            handle = IntPtr.Zero;
            throw new InvalidOperationException("should not be invoked for an unrelated library name");
        }

        IntPtr handle = SquadBridgeLibraryResolver.ResolveCore("some_other_library", isWindows: true, CalledUnexpectedly);

        Assert.Equal(IntPtr.Zero, handle);
    }

    [Fact]
    public void ResolveCore_OnNonWindows_ReturnsZeroWithoutCallingTheLoadDelegate()
    {
        bool CalledUnexpectedly(string path, out IntPtr handle)
        {
            handle = IntPtr.Zero;
            throw new InvalidOperationException("should not be invoked on a non-Windows OS");
        }

        IntPtr handle = SquadBridgeLibraryResolver.ResolveCore(SquadBridgeNative.LibraryName, isWindows: false, CalledUnexpectedly);

        Assert.Equal(IntPtr.Zero, handle);
    }

    [Fact]
    public void ResolveCore_OnWindows_WhenTheFirstCandidateLoads_ReturnsItsHandleWithoutTryingTheSecond()
    {
        var expectedHandle = new IntPtr(0x1234);
        int calls = 0;

        bool LoadFirstOnly(string path, out IntPtr handle)
        {
            calls++;
            if (calls == 1)
            {
                handle = expectedHandle;
                return true;
            }
            handle = IntPtr.Zero;
            throw new InvalidOperationException("should not probe the second candidate once the first succeeded");
        }

        IntPtr handle = SquadBridgeLibraryResolver.ResolveCore(SquadBridgeNative.LibraryName, isWindows: true, LoadFirstOnly);

        Assert.Equal(expectedHandle, handle);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void ResolveCore_OnWindows_WhenOnlyTheSecondCandidateLoads_ReturnsItsHandle()
    {
        var expectedHandle = new IntPtr(0x5678);
        int calls = 0;

        bool LoadSecondOnly(string path, out IntPtr handle)
        {
            calls++;
            if (calls == 2)
            {
                handle = expectedHandle;
                return true;
            }
            handle = IntPtr.Zero;
            return false;
        }

        IntPtr handle = SquadBridgeLibraryResolver.ResolveCore(SquadBridgeNative.LibraryName, isWindows: true, LoadSecondOnly);

        Assert.Equal(expectedHandle, handle);
        Assert.Equal(2, calls);
    }
}
