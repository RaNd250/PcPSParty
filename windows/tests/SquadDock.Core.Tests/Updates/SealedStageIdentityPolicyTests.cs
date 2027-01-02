// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class SealedStageIdentityPolicyTests
{
    private static string Hex(char ch,int length=64)=>new(ch,length);
    private static readonly JournalArtifact Original=new("2027.1.12.0","v2027.1.12.0-beta.6",123,24,Hex('a',40),1024,Hex('b'),Hex('c'),Hex('d'),Hex('e'),2,Hex('f'));
    [Fact]
    public void ExactOriginalPendingAndReverifiedIdentityMatches() => SealedStageIdentityPolicy.RequireExact(Original,Original with { },Original with { });
    [Theory]
    [InlineData("manifest")][InlineData("signature")][InlineData("tag")][InlineData("release")][InlineData("source")][InlineData("serial")]
    [InlineData("version")][InlineData("helper")][InlineData("protocol")][InlineData("closure")][InlineData("hash")][InlineData("size")]
    public void RefusesEveryChangedIdentityFieldEvenIfInstallerBytesOtherwiseMatch(string field)
    {
        var changed=field switch
        {
            "manifest"=>Original with {ManifestSha256=Hex('9')},"signature"=>Original with {SignatureSha256=Hex('9')},
            "tag"=>Original with {Tag="v2027.1.12.0-beta.7"},"release"=>Original with {ReleaseId=124},"source"=>Original with {SourceCommit=Hex('9',40)},
            "serial"=>Original with {Serial=25},"version"=>Original with {Version="2027.1.13.0"},"helper"=>Original with {HelperClosureSha256=Hex('9')},
            "protocol"=>Original with {HelperProtocol=3},"closure"=>Original with {PayloadClosureSha256=Hex('9')},
            "hash"=>Original with {InstallerSha256=Hex('9')},_=>Original with {InstallerSize=2048}
        };
        Assert.Throws<CryptographicException>(()=>SealedStageIdentityPolicy.RequireExact(Original,changed,changed));
        Assert.Throws<CryptographicException>(()=>SealedStageIdentityPolicy.RequireExact(Original,Original,changed));
    }
}
