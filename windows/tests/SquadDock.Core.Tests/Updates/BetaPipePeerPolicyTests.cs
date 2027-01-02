// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class BetaPipePeerPolicyTests
{
    private const string UserSid = "S-1-5-21-1-2-3-1000", OtherSid = "S-1-5-21-1-2-3-1001";
    private static readonly BetaPipePeerExpectation Normal = new(101, 2, UserSid, BetaPipePeerRole.NormalInteractiveUser);
    private static readonly BetaPipePeerObservation Valid = new()
    {
        KernelPeerPidBefore = 101, KernelPeerPidAfter = 101, HeldProcessPid = 101,
        ExpectedProcessHandleHeld = true, ProcessAlive = true, ProcessSessionId = 2, TokenSessionId = 2,
        UserSid = UserSid, PrimaryToken = true, TokenRoleKnown = true, InteractiveUser = true, NotServiceOrSystem = true,
        NotAppContainer = true, ProtectedInstalledImage = true, RegisteredInstallIdentity = true, NoReparseVerified = true
    };
    [Fact]
    public void CorrelationIsRandomCanonicalLocalOnlyAndBoundToExpectedPid()
    {
        var first = BetaPipeCorrelation.Create(101); var second = BetaPipeCorrelation.Create(101);
        Assert.NotEqual(first.Name,second.Name);
        Assert.Equal(@"\\.\pipe\"+first.Name,first.LocalPath);
        Assert.Equal(first.ChallengeCopy(),BetaPipeCorrelation.Parse(first.Name,101).ChallengeCopy());
        byte[] copy=first.ChallengeCopy(); copy[0]^=0xff; Assert.NotEqual(copy,first.ChallengeCopy());
        Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.Parse(first.LocalPath,101));
        Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.Parse(first.Name,102));
        Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.Parse(first.Name+"\\subpath",101));
        Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.Parse(first.Name.ToUpperInvariant(),101));
        Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.FromChallenge(0,first.ChallengeCopy()));
        Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.FromChallenge(101,new byte[32]));
        Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.FromChallenge(101,new byte[]{1}));
    }
    [Fact]
    public void ManualRepairHasDistinctNamespaceHeadBoundFrameAndNormalTokenRole()
    {
        var update=BetaPipeCorrelation.Create(101); var repair=BetaPipeCorrelation.CreateManualRepair(101);
        Assert.True(repair.IsManualRepair); Assert.False(update.IsManualRepair);
        Assert.Equal(repair.ChallengeCopy(),BetaPipeCorrelation.ParseManualRepair(repair.Name,101).ChallengeCopy());
        Assert.Equal(repair.ChallengeCopy(),BetaPipeCorrelation.ParseManualRepair(repair.Name).ChallengeCopy());
        Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.ParseManualRepair(repair.Name.Replace(".101.",".0101.")));
        Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.ParseManualRepair(update.Name));
        Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.Parse(repair.Name,101));
        Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.ParseManualRepair(update.Name,101));
        Assert.Throws<InvalidDataException>(()=>BetaPipeCorrelation.ParseManualRepair(repair.Name,102));
        var one=BetaRecoveryIntentCodec.HeadBoundChallenge(repair,new string('a',64));
        var two=BetaRecoveryIntentCodec.HeadBoundChallenge(repair,new string('b',64));
        Assert.NotEqual(one,two);
        byte[] frame=BetaRecoveryIntentCodec.Encode(one,BetaRecoveryFrame.ConfirmExactPrevious);
        Assert.Throws<InvalidDataException>(()=>BetaRecoveryIntentCodec.Decode(frame,two));
        Assert.Throws<InvalidDataException>(()=>BetaRecoveryIntentCodec.HeadBoundChallenge(update,new string('a',64)));
        Assert.Throws<InvalidDataException>(()=>BetaRecoveryIntentCodec.HeadBoundChallenge(repair,new string('A',64)));
        var role=Normal with { Role=BetaPipePeerRole.NormalManualRepair };
        Assert.True(BetaPipePeerPolicy.Allows(role,Valid));
        Assert.False(BetaPipePeerPolicy.Allows(role,Valid with { Elevated=true,AdministratorEnabled=true }));
        Assert.False(BetaPipePeerPolicy.Allows(role,Valid with { UserSid=OtherSid }));
        Assert.False(BetaPipePeerPolicy.Allows(role,Valid with { ProtectedInstalledImage=false }));
    }
    [Theory]
    [InlineData("S-1-5-21-1-2-3-1000", true)]
    [InlineData("S-1-12-1-1-2-3-4", true)]
    [InlineData("S-1-5-18", false)]
    [InlineData("S-1-5-19", false)]
    [InlineData("S-1-5-20", false)]
    [InlineData("S-1-5-80-1-2-3-4-5", false)]
    [InlineData("S-1-5-32-544", false)]
    [InlineData("S-1-5-21-1-02-3-1000", false)]
    [InlineData("S-1-5-21-1-2-3-4294967296", false)]
    [InlineData("S-1-5-21-1-2-3-1000)(A;;FA;;;WD)", false)]
    public void UserSidShapeIsCanonicalAndRejectsSystemServiceAndInjection(string sid,bool expected) => Assert.Equal(expected,BetaPipePeerPolicy.IsCanonicalUserSid(sid));

    [Fact]
    public void EveryMissingOrAmbiguousPeerObservationRejects()
    {
        Assert.True(BetaPipePeerPolicy.Allows(Normal,Valid));
        Assert.False(BetaPipePeerPolicy.Allows(Normal,new()));
        foreach(var bad in new[]{Valid with { KernelPeerPidBefore=102 }, Valid with { KernelPeerPidAfter=102 }, Valid with { HeldProcessPid=102 },
            Valid with { ExpectedProcessHandleHeld=false }, Valid with { ProcessAlive=false }, Valid with { ProcessSessionId=0 }, Valid with { TokenSessionId=3 },
            Valid with { UserSid=OtherSid }, Valid with { UserSid=null }, Valid with { PrimaryToken=false }, Valid with { TokenRoleKnown=false },
            Valid with { InteractiveUser=false }, Valid with { NotServiceOrSystem=false }, Valid with { NotAppContainer=false }, Valid with { Elevated=true },
            Valid with { AdministratorEnabled=true }, Valid with { ProtectedInstalledImage=false }, Valid with { RegisteredInstallIdentity=false },
            Valid with { NoReparseVerified=false }}) Assert.False(BetaPipePeerPolicy.Allows(Normal,bad));
        Assert.False(BetaPipePeerPolicy.Allows(Normal with { SessionId=0 },Valid));
        Assert.False(BetaPipePeerPolicy.Allows(Normal with { ExpectedPid=0 },Valid));
        Assert.False(BetaPipePeerPolicy.Allows(Normal with { AuthorizedNormalSid="S-1-5-18" },Valid with { UserSid="S-1-5-18" }));
        Assert.False(BetaPipePeerPolicy.Allows(Normal with { Role=BetaPipePeerRole.Unknown },Valid));
    }
    [Fact]
    public void ElevatedPeerMustBeSameAccountSameSessionAndEnabledAdmin()
    {
        var helper=Normal with { Role=BetaPipePeerRole.ElevatedInteractiveAdministrator };
        var admin=Valid with { Elevated=true,AdministratorEnabled=true };
        Assert.True(BetaPipePeerPolicy.Allows(helper,admin));
        Assert.False(BetaPipePeerPolicy.Allows(helper,Valid));
        Assert.False(BetaPipePeerPolicy.Allows(helper,admin with { Elevated=false }));
        Assert.False(BetaPipePeerPolicy.Allows(helper,admin with { AdministratorEnabled=false }));
        Assert.False(BetaPipePeerPolicy.Allows(helper,admin with { UserSid=OtherSid }));
        Assert.False(BetaPipePeerPolicy.Allows(helper,admin with { TokenSessionId=3 }));
    }
    [Fact]
    public async Task ResponseIsFixedBoundedCorrelationAndNeverClaimsInstall()
    {
        byte[] nonce=BetaPipeCorrelation.Create(101).ChallengeCopy();
        foreach(var result in new[]{BetaPipeAcknowledgement.Rejected,BetaPipeAcknowledgement.VerifiedStaging})
        {
            using var stream=new MemoryStream(); await BetaPipeResponse.WriteAsync(stream,nonce,result);
            Assert.Equal(37,stream.Length); stream.Position=0; Assert.Equal(result,await BetaPipeResponse.ReadAsync(stream,nonce));
            byte[] data=stream.ToArray(); byte[] wrong=nonce.ToArray(); wrong[0]^=0xff;
            await Assert.ThrowsAsync<InvalidDataException>(()=>BetaPipeResponse.ReadAsync(new MemoryStream(data),wrong));
            await Assert.ThrowsAsync<EndOfStreamException>(()=>BetaPipeResponse.ReadAsync(new MemoryStream(data[..^1]),nonce));
            await Assert.ThrowsAsync<InvalidDataException>(()=>BetaPipeResponse.ReadAsync(new MemoryStream([..data,0]),nonce));
            data[^1]=0; await Assert.ThrowsAsync<InvalidDataException>(()=>BetaPipeResponse.ReadAsync(new MemoryStream(data),nonce));
        }
        await Assert.ThrowsAsync<InvalidDataException>(()=>BetaPipeResponse.WriteAsync(new MemoryStream(),nonce,(BetaPipeAcknowledgement)0));
    }
}
