// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class BetaGuiActivityPolicyTests
{
    private static readonly BetaGuiActivity Idle=new(true,false,true,true,true,true,true,false,true,true,false,false,true,TimeSpan.FromSeconds(1));
    [Fact]
    public void AffirmativeLocalIdleDoesNotClaimProtectedMachineAuthority()
    {
        var s=BetaGuiActivityPolicy.Project(Idle,BetaUpdateBootstrapState.Ready);
        Assert.True(BetaGuiActivityPolicy.LocallyIdle(s));
        Assert.False(s.InstalledPathVerified);Assert.False(s.CurrentUserVerified);
        Assert.Equal(BetaUpdateActivity.Unknown,s.OtherClientSession);
        Assert.Equal(BetaUpdateRunDecision.UnverifiedInstallContext,BetaUpdateRunPolicy.Evaluate(s));
    }
    [Fact]
    public void MissingBusyStaleOrChangedUiFactsAlwaysDeferOrCancel()
    {
        foreach(var bad in new[]{Idle with{WindowVisible=false},Idle with{ClosingOrCancelled=true},Idle with{OptedIn=false},
            Idle with{AccountKnown=false},Idle with{PartyKnown=false},Idle with{StatusAgreement=false},Idle with{ExplicitPartyIdle=false},
            Idle with{PartyBusy=true},Idle with{AudioKnown=false},Idle with{AudioIdle=false},Idle with{UserOperationBusy=true},
            Idle with{DialogBusy=true},Idle with{SessionUnchanged=false},Idle with{SinceConfirmedPoll=TimeSpan.FromSeconds(6)},
            Idle with{SinceConfirmedPoll=TimeSpan.FromSeconds(-1)}})
            Assert.False(BetaGuiActivityPolicy.LocallyIdle(BetaGuiActivityPolicy.Project(bad,BetaUpdateBootstrapState.Ready)));
        Assert.False(BetaGuiActivityPolicy.LocallyIdle(BetaGuiActivityPolicy.Project(Idle,BetaUpdateBootstrapState.MissingTrustedKey)));
        Assert.False(BetaGuiActivityPolicy.LocallyIdle(BetaGuiActivityPolicy.Project(Idle,BetaUpdateBootstrapState.ProtectedHelperUnavailable)));
    }
    [Fact]
    public void AccountAndPartyProofRequiresActualParsedBridgeStatus()
    {
        var account=new SquadDock.Core.ViewModels.AccountViewModel(null);
        var party=new SquadDock.Core.ViewModels.PartyViewModel(null);
        Assert.False(account.StatusKnown);Assert.False(party.UpdateIdleKnown);
        account.ApplyStatusJson("{\"signed_in\":false,\"party\":null}");
        party.ApplyStatusJson("{\"signed_in\":false,\"party\":null}");
        Assert.True(account.StatusKnown);Assert.True(party.UpdateIdleKnown);
        Assert.False(party.StatusSignedIn);
        account.ApplyStatusJson("{}");party.ApplyStatusJson("{}");
        Assert.False(account.StatusKnown);Assert.False(party.UpdateIdleKnown);
        party.ApplyStatusJson("{\"signed_in\":true,\"party\":{\"stage\":\"failed\"}}");
        Assert.True(party.StatusKnown);Assert.False(party.UpdateIdleKnown);
        party.ApplyStatusJson("{\"signed_in\":true,\"party\":{\"stage\":\"left\"}}");
        Assert.True(party.UpdateIdleKnown);
        party.ApplyStatusJson("{\"signed_in\":false,\"party\":{\"stage\":\"live\"}}");
        Assert.False(party.UpdateIdleKnown);
    }
}
