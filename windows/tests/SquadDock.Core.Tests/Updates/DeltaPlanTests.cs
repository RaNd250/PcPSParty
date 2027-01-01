// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public class DeltaPlanTests
{
    private static DeltaFile F(string path, char digest = 'a', long size = 10) => new(path, size, new string(digest, 64));

    [Fact]
    public void PlansCompleteChangedFileSetWithoutSelectingUnchangedRuntime()
    {
        var plan = DeltaPlanner.Create(
            [F("SquadDock.Windows.exe"), F("SquadDock.Core.dll"), F("libopus-0.dll"), F("old.pdb")],
            [F("SquadDock.Windows.exe", 'b', 12), F("SquadDock.Core.dll", 'c', 14), F("libopus-0.dll"), F("new.pdb", 'd', 7)]);
        Assert.Equal(new[] { "SquadDock.Core.dll", "SquadDock.Windows.exe", "new.pdb" }, plan.AddOrReplace.Select(x => x.Path));
        Assert.Equal(new[] { "old.pdb" }, plan.Remove.Select(x => x.Path));
        Assert.Equal(new[] { "libopus-0.dll" }, plan.Unchanged.Select(x => x.Path));
        Assert.Equal(33, plan.PayloadBytes);
    }

    [Theory]
    [InlineData("../bad.dll")]
    [InlineData("a/../bad.dll")]
    [InlineData("./bad.dll")]
    [InlineData("C:/bad.dll")]
    [InlineData("/bad.dll")]
    [InlineData("//server/share/file.dll")]
    [InlineData("a\\b.dll")]
    [InlineData("a//b.dll")]
    [InlineData("a/b.dll:stream")]
    [InlineData("a/b.dll.")]
    [InlineData("a/b.dll ")]
    [InlineData("a/ b.dll")]
    [InlineData("NUL.dll")]
    [InlineData("aux/file.dll")]
    [InlineData("COM1.txt")]
    [InlineData("LPT9.txt")]
    [InlineData("a*")]
    [InlineData("a%2fb")]
    public void RejectsUnsafeWindowsRelativePaths(string path) =>
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([F("base.dll")], [F(path)]));

    [Fact]
    public void RejectsEmptyDuplicateCaseCollisionAndInvalidMetadata()
    {
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([], [F("base.dll")]));
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([F("base.dll")], []));
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([F("base.dll"), F("base.dll")], [F("base.dll")]));
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([F("base.dll"), F("BASE.dll")], [F("base.dll")]));
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([F("base.dll")], [F("BASE.dll")]));
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([F("base.dll")], [F("base.dll", 'a', 11)]));
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([F("base.dll")], [F("base.dll", 'A')]));
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([F("base.dll")], [F("base.dll", 'a', -1)]));
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([F("base.dll")], [F("base.dll", 'a', 1024L * 1024 * 1024 + 1)]));
    }

    [Fact]
    public void RejectsAmbiguousFileDirectoryLayouts()
    {
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([F("a"), F("a/b")], [F("b")]));
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([F("a")], [F("a/b")]));
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([F("a/b")], [F("a")]));
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([F("a/b"), F("A/c")], [F("b")]));
        Assert.Throws<InvalidDataException>(() => DeltaPlanner.Create([F("a/b")], [F("A/c")]));
    }

    [Fact]
    public void ExactInventoryReturnsNoPayload()
    {
        var files = new[] { F("Assets/app.ico"), F("resources.pri"), F("BridgeNotices/license.txt") };
        var plan = DeltaPlanner.Create(files, files.Reverse());
        Assert.Empty(plan.AddOrReplace);
        Assert.Empty(plan.Remove);
        Assert.Equal(0, plan.PayloadBytes);
        Assert.Equal(3, plan.Unchanged.Count);
    }
}
