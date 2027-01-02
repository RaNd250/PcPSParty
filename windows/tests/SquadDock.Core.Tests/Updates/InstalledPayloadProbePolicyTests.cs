// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class InstalledPayloadProbePolicyTests
{
    private const string Directory = @"C:\Program Files\Squadock", Version = "2027.1.12.0", Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string Uninstall = "\"" + Directory + "\\unins000.exe\"";
    private static readonly string Hash = new('a',64);
    private static byte[] Build(string version = Version, string commit = Commit, string end = "\n") =>
        Encoding.UTF8.GetBytes("Squadock.Windows — UNSIGNED PUBLIC BETA" + end + "Version: " + version + end + "Commit: " + commit + end);

    [Theory]
    [InlineData("\"C:\\Program Files\\Squadock\\unins000.exe\"", "unins000")]
    [InlineData("\"C:\\Program Files\\Squadock\\unins019.exe\"", "unins019")]
    public void RegisteredExactInnoStemIsTheOnlyException(string command, string stem) =>
        Assert.Equal(stem, InstalledPayloadProbePolicy.VerifyRegistration(Directory, Directory + "\\", command, Version, Version));

    [Theory]
    [InlineData("C:\\Program Files\\Squadock\\unins000.exe")]
    [InlineData("\"C:\\Program Files\\Squadock\\unins000.exe\" /SILENT")]
    [InlineData("\"C:\\Program Files\\Squadock\\evil.exe\"")]
    [InlineData("\"C:\\Program Files\\Squadock\\unins0000.exe\"")]
    [InlineData("\"C:\\Program Files\\Squadock\\nested\\unins000.exe\"")]
    [InlineData("\"C:\\fake\\Squadock\\unins000.exe\"")]
    [InlineData("\"C:\\Program Files\\Squadock\\unins000.exe:stream\"")]
    public void RejectsAlternateExecutablePathArgumentOrStream(string command) =>
        Assert.Throws<InvalidDataException>(() => InstalledPayloadProbePolicy.VerifyRegistration(Directory, Directory, command, Version, Version));

    [Fact]
    public void RejectsWrongRegisteredFolderAndInstalledVersion()
    {
        Assert.Throws<InvalidDataException>(() => InstalledPayloadProbePolicy.VerifyRegistration(Directory, @"C:\other\Squadock", Uninstall, Version, Version));
        Assert.Throws<InvalidDataException>(() => InstalledPayloadProbePolicy.VerifyRegistration(Directory, Directory, Uninstall, "2027.1.11.0", Version));
    }

    [Fact]
    public void AcceptsExactUtf8BuildIdentityWithPowerShellBomAndCrLf()
    {
        InstalledPayloadProbePolicy.VerifyBuildInfo(Build(), Version, Commit);
        byte[] bom = [0xef, 0xbb, 0xbf, ..Build(end:"\r\n")];
        InstalledPayloadProbePolicy.VerifyBuildInfo(bom, Version, Commit);
    }

    [Fact]
    public void RejectsWrongVersionCommitDuplicateFieldsMalformedEncodingAndOversizedBuildInfo()
    {
        Assert.Throws<InvalidDataException>(() => InstalledPayloadProbePolicy.VerifyBuildInfo(Build("2027.1.11.0"), Version, Commit));
        Assert.Throws<InvalidDataException>(() => InstalledPayloadProbePolicy.VerifyBuildInfo(Build(commit: new string('b',40)), Version, Commit));
        Assert.Throws<InvalidDataException>(() => InstalledPayloadProbePolicy.VerifyBuildInfo([..Build(), ..Encoding.UTF8.GetBytes(" version: " + Version)], Version, Commit));
        Assert.Throws<InvalidDataException>(() => InstalledPayloadProbePolicy.VerifyBuildInfo([..Build(), ..Encoding.UTF8.GetBytes("Commit: " + Commit)], Version, Commit));
        Assert.Throws<InvalidDataException>(() => InstalledPayloadProbePolicy.VerifyBuildInfo([..Build(), 0xff], Version, Commit));
        Assert.Throws<InvalidDataException>(() => InstalledPayloadProbePolicy.VerifyBuildInfo(new byte[InstalledPayloadProbePolicy.MaxBuildInfoBytes + 1], Version, Commit));
    }

    [Theory]
    [InlineData("Wrong", Version, Version, true)]
    [InlineData("Squadock", "2027.1.11.0", Version, true)]
    [InlineData("Squadock", Version, "2027.1.11.0", true)]
    [InlineData("Squadock", Version, Version, false)]
    public void NativePeIdentityRejectsWrongArchitectureOrVersion(string product, string file, string productVersion, bool x64) =>
        Assert.Throws<InvalidDataException>(() => InstalledPayloadProbePolicy.VerifyPeIdentity(Version, product, file, productVersion, x64));

    [Fact]
    public void PeIdentityRequiresAllExpectedFields() => InstalledPayloadProbePolicy.VerifyPeIdentity(Version, "Squadock", Version, Version, true);

    [Fact]
    public void ExpectedDirectoriesAreExactAncestorsOfManagedFiles()
    {
        ManagedPayloadEntry[] entries = [new("BUILD-INFO.txt",Hash),new("Squadock.Windows.exe",Hash),new("Assets/logo.png",Hash),new("Runtime/en-US/strings.dll",Hash)];
        var directories = InstalledPayloadProbePolicy.ExpectedDirectories(entries);
        Assert.True(directories.SetEquals(["Assets","Runtime","Runtime/en-US"])); Assert.DoesNotContain("assets",directories);
    }

    [Fact]
    public void RejectsMissingIdentityFilesCaseAliasedDirectoriesAndFileDirectoryCollision()
    {
        ManagedPayloadEntry[] required = [new("BUILD-INFO.txt",Hash),new("Squadock.Windows.exe",Hash)];
        Assert.Throws<InvalidDataException>(() => InstalledPayloadProbePolicy.ExpectedDirectories([new("BUILD-INFO.txt",Hash)]));
        Assert.Throws<InvalidDataException>(() => InstalledPayloadProbePolicy.ExpectedDirectories([..required,new("Assets/logo.png",Hash),new("assets/other.png",Hash)]));
        Assert.Throws<InvalidDataException>(() => InstalledPayloadProbePolicy.ExpectedDirectories([..required,new("Assets",Hash),new("Assets/logo.png",Hash)]));
    }
}
