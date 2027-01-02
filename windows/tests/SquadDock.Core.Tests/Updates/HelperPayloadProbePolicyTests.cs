// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class HelperPayloadProbePolicyTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private static byte[] Info(string header = "Squadock.UpdateHelper — DISABLED QA FOUNDATION", string protocol = "2", string version = "2.0.0.0", string execution = "false") =>
        Encoding.UTF8.GetBytes($"{header}\r\nProtocol: {protocol}\r\nVersion: {version}\r\nCommit: {Commit}\r\nBuilt by: fixture\r\nExecutionEnabled: {execution}\r\n");
    [Fact]
    public void VerifiedQaMetadataExplicitlyNotExecutionReady()
    {
        var identity = HelperPayloadProbePolicy.VerifyBuildInfo([0xef,0xbb,0xbf,..Info()],2);
        Assert.Equal(2,identity.Protocol); Assert.Equal("2.0.0.0",identity.Version);Assert.Equal(Commit,identity.SourceCommit);Assert.False(identity.ExecutionEnabledClaim);
    }
    [Fact]
    public void DistinctFutureProductionMetadataIsOnlyAClaim()
    {
        var identity=HelperPayloadProbePolicy.VerifyBuildInfo(Info(header:"Squadock.UpdateHelper — PROTECTED UPDATE HELPER",execution:"true"),2);
        Assert.True(identity.ExecutionEnabledClaim);
    }
    [Theory]
    [InlineData("3","2.0.0.0","false")]
    [InlineData("2","2.1.0.0","false")]
    [InlineData("2","2.0.0.0","true")]
    [InlineData("2","2.0.0.0","FALSE")]
    public void RejectsMismatchedProtocolVersionOrQaCapability(string protocol,string version,string execution) =>
        Assert.Throws<InvalidDataException>(()=>HelperPayloadProbePolicy.VerifyBuildInfo(Info(protocol:protocol,version:version,execution:execution),2));
    [Fact]
    public void RejectsDuplicateFieldsWrongExpectedProtocolAndInvalidEncoding()
    {
        Assert.Throws<InvalidDataException>(()=>HelperPayloadProbePolicy.VerifyBuildInfo([..Info(),..Encoding.UTF8.GetBytes("Protocol: 2")],2));
        Assert.Throws<InvalidDataException>(()=>HelperPayloadProbePolicy.VerifyBuildInfo(Info(),3));
        Assert.Throws<InvalidDataException>(()=>HelperPayloadProbePolicy.VerifyBuildInfo([..Info(),0xff],2));
    }
    [Theory]
    [InlineData("Squadock.UpdateHelper","2.0.0.0","2.0.0.0",true)]
    [InlineData("Squadock Update Helper","2027.1.12.0","2.0.0.0",true)]
    [InlineData("Squadock Update Helper","2.0.0.0","2.0.0.0",false)]
    public void RejectsWrongPeIdentity(string product,string file,string productVersion,bool x64)=>Assert.Throws<InvalidDataException>(()=>HelperPayloadProbePolicy.VerifyPeIdentity(product,file,productVersion,x64));
    [Fact]
    public void RequiresSeparateHelperExeAndBuildInfo()
    {
        string hash=new('a',64);
        HelperPayloadProbePolicy.VerifyPeIdentity("Squadock Update Helper","2.0.0.0","2.0.0.0",true);
        Assert.True(HelperPayloadProbePolicy.ExpectedDirectories([new("Squadock.UpdateHelper.exe",hash),new("HELPER-BUILD-INFO.txt",hash),new("Runtime/a.dll",hash)]).SetEquals(["Runtime"]));
        Assert.Throws<InvalidDataException>(()=>HelperPayloadProbePolicy.ExpectedDirectories([new("Squadock.Windows.exe",hash),new("BUILD-INFO.txt",hash)]));
    }
}
