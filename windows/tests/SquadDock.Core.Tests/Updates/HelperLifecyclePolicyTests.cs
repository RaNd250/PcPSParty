// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class HelperLifecyclePolicyTests
{
    private static readonly Guid InstallId=Guid.NewGuid(); private const string Sid="S-1-5-21-1-2-3-1001";
    private static string Hex(char ch,int length=64)=>new(ch,length);
    private static byte[] Index(char hash='a')=>Encoding.UTF8.GetBytes(string.Join('\n',new[]{"HELPER-BUILD-INFO.txt","Runtime/a.dll","Runtime/en-US/strings.dll","Squadock.UpdateHelper.exe"}.OrderBy(x=>x,StringComparer.Ordinal).Select(x=>Hex(hash)+"  "+x))+"\n");
    private static JournalArtifact Artifact(int version,long serial,byte[] index)=>new($"2027.1.{version}.0",$"v2027.1.{version}.0-beta.{serial}",serial,serial,Hex('b',40),123,Hex('c'),Hex('d'),Hex('e'),Hex('f'),2,JournalArtifact.Digest(index));
    private static readonly JournalArtifact Prior=Artifact(11,23,Index());
    private static BetaJournalState Initial()=>BetaInstallJournal.Initialize(InstallId,Sid,Hex('a'),Prior);
    private static HelperLifecycleAuthority Authority()=>new(InstallId,Sid,true,true,true,true,true,true,true,true);
    private static HelperOwnershipObservation Absent()=>new(false,true,ReadOnlyMemory<byte>.Empty,[],[]);
    private static HelperOwnershipObservation Owned()
    {
        byte[] index=Index(); var entries=ManagedPayloadInventory.ParseVerified(index,Prior.HelperClosureSha256,ManagedInventoryKind.Helper);
        return new(true,true,index,[..entries,new(ManagedPayloadInventory.HelperFileName,Prior.HelperClosureSha256)],["Runtime","Runtime/en-US"]);
    }
    private static HelperLifecycleCandidate Candidate(JournalArtifact artifact,byte[] index)=>new(artifact,Hex('a'),true,true,index);
    private static BetaJournalState WithBurnedFloor()=>Initial() with { Revision=4, SerialFloor=25 };
    private static void NoRemoval(HelperLifecyclePlan plan)
    {
        Assert.Empty(plan.RemoveOwnedFiles);Assert.Empty(plan.RemoveEmptyOwnedDirectories);Assert.False(plan.RemoveRootOnlyIfEmpty);Assert.True(plan.RetainUserData);Assert.True(plan.RetainProtectedJournalAndAnchor);
    }
    [Fact]
    public void OrdinaryAppSetupNeverOwnsOrTouchesHelperEvenWithUnknownObservation()
    {
        var plan=HelperLifecyclePolicy.Plan(HelperLifecycleAction.OrdinaryAppInstallOrUpdate,Initial(),Authority() with { HelperNotRunning=false },Owned() with { FixedRootAndAclVerified=false });
        Assert.Equal(HelperLifecycleOutcome.NoHelperChange,plan.Outcome);NoRemoval(plan);Assert.Empty(plan.InstallExactFiles);Assert.False(plan.RevokeProtectedConsentFirst);
    }
    [Fact]
    public void FirstManualBootstrapRequiresAbsentRootAndExactAuthenticatedCandidate()
    {
        var plan=HelperLifecyclePolicy.Plan(HelperLifecycleAction.ManualBootstrap,null,Authority(),Absent(),Candidate(Prior,Index()));
        Assert.Equal(HelperLifecycleOutcome.InstallPlan,plan.Outcome);Assert.Equal(23,plan.MinimumRetainedSerialFloor);Assert.True(plan.RequireIndependentManualReEnrollment);NoRemoval(plan);
        Assert.Contains("Squadock.UpdateHelper.exe",plan.InstallExactFiles);Assert.Contains(ManagedPayloadInventory.HelperFileName,plan.InstallExactFiles);
        Assert.Equal(HelperLifecycleOutcome.Refused,HelperLifecyclePolicy.Plan(HelperLifecycleAction.ManualBootstrap,null,Authority(),Owned(),Candidate(Prior,Index())).Outcome);
        Assert.Equal(HelperLifecycleOutcome.Refused,HelperLifecyclePolicy.Plan(HelperLifecycleAction.ManualBootstrap,null,Authority(),Absent(),Candidate(Prior,Index()) with { IndependentlyVerifiedSignedCurrentAppAndHelper=false }).Outcome);
        Assert.Equal(HelperLifecycleOutcome.Refused,HelperLifecyclePolicy.Plan(HelperLifecycleAction.ManualBootstrap,null,Authority(),Absent(),Candidate(Prior,Index('b'))).Outcome);
    }
    [Theory]
    [InlineData("wrong-owner")][InlineData("wrong-install")][InlineData("no-uac")][InlineData("no-approval")][InlineData("not-elevated")]
    [InlineData("client-active")][InlineData("helper-active")][InlineData("held-handle")][InlineData("no-maintenance")][InlineData("unverified-root")]
    public void ExplicitUninstallRefusesWithoutEveryAuthorityOwnershipAndIdleGate(string condition)
    {
        var auth=Authority();var observed=Owned();
        switch(condition)
        {
            case "wrong-owner":auth=auth with { UserSid=Sid+"1" };break;
            case "wrong-install":auth=auth with { InstallId=Guid.NewGuid() };break;
            case "no-uac":auth=auth with { ExplicitUacApproved=false };break;
            case "no-approval":auth=auth with { ExplicitLifecycleApproval=false };break;
            case "not-elevated":auth=auth with { ElevatedTrustedBootstrap=false };break;
            case "client-active":auth=auth with { AllClientsStopped=false };break;
            case "helper-active":auth=auth with { HelperNotRunning=false };break;
            case "held-handle":auth=auth with { NoHelperHandlesHeld=false };break;
            case "no-maintenance":auth=auth with { ExclusiveBootstrapMaintenanceOwned=false };break;
            default:observed=observed with { FixedRootAndAclVerified=false };break;
        }
        var plan=HelperLifecyclePolicy.Plan(HelperLifecycleAction.ExplicitAppUninstall,Initial(),auth,observed);
        Assert.Equal(HelperLifecycleOutcome.Refused,plan.Outcome);NoRemoval(plan);Assert.False(plan.RevokeProtectedConsentFirst);
    }
    [Fact]
    public void ExactUninstallPlansOnlyVerifiedRelativeFilesAndEmptyDirectoriesPreservesProtectedFloor()
    {
        var plan=HelperLifecyclePolicy.Plan(HelperLifecycleAction.ExplicitAppUninstall,WithBurnedFloor(),Authority(),Owned());
        Assert.Equal(HelperLifecycleOutcome.UninstallPlan,plan.Outcome);Assert.True(plan.RevokeProtectedConsentFirst);Assert.True(plan.RetainProtectedJournalAndAnchor);Assert.True(plan.RetainUserData);Assert.Equal(25,plan.MinimumRetainedSerialFloor);
        Assert.Equal(new[]{"HELPER-BUILD-INFO.txt","HELPER-FILES.SHA256","Runtime/a.dll","Runtime/en-US/strings.dll","Squadock.UpdateHelper.exe"},plan.RemoveOwnedFiles);
        Assert.Equal(new[]{"Runtime/en-US","Runtime"},plan.RemoveEmptyOwnedDirectories);Assert.True(plan.RemoveRootOnlyIfEmpty);Assert.Empty(plan.InstallExactFiles);
        var absent=HelperLifecyclePolicy.Plan(HelperLifecycleAction.ExplicitAppUninstall,WithBurnedFloor(),Authority(),Absent());
        Assert.Equal(HelperLifecycleOutcome.UninstallPlan,absent.Outcome);Assert.True(absent.RevokeProtectedConsentFirst);NoRemoval(absent);
    }
    [Theory]
    [InlineData("extra")][InlineData("missing")][InlineData("changed-hash")][InlineData("case-alias")][InlineData("foreign-directory")][InlineData("missing-index")][InlineData("wrong-index")][InlineData("inconsistent-absence")]
    public void ForeignModifiedOrUnknownObjectsNeverBecomeCleanupTargets(string condition)
    {
        var observed=Owned();
        observed=condition switch
        {
            "extra"=>observed with { ObservedFiles=[..observed.ObservedFiles,new("foreign.txt",Hex('a'))] },
            "missing"=>observed with { ObservedFiles=observed.ObservedFiles.Skip(1).ToArray() },
            "changed-hash"=>observed with { ObservedFiles=observed.ObservedFiles.Select(x=>x.RelativePath=="Runtime/a.dll"?x with{Sha256=Hex('9')}:x).ToArray() },
            "case-alias"=>observed with { ObservedFiles=observed.ObservedFiles.Select(x=>x.RelativePath=="Runtime/a.dll"?x with{RelativePath="runtime/a.dll"}:x).ToArray() },
            "foreign-directory"=>observed with { ObservedDirectories=[..observed.ObservedDirectories,"foreign"] },
            "missing-index"=>observed with { ObservedFiles=observed.ObservedFiles.Where(x=>x.RelativePath!=ManagedPayloadInventory.HelperFileName).ToArray() },
            "wrong-index"=>observed with { ExactInventoryBytes=Index('b') },
            _=>observed with { DirectoryPresent=false }
        };
        var plan=HelperLifecyclePolicy.Plan(HelperLifecycleAction.ExplicitAppUninstall,Initial(),Authority(),observed);
        Assert.Equal(HelperLifecycleOutcome.Refused,plan.Outcome);NoRemoval(plan);Assert.False(plan.RevokeProtectedConsentFirst);
    }
    [Fact]
    public void UnenrolledExistingDirectoryAndPendingJournalBlockUninstall()
    {
        Assert.Equal(HelperLifecycleOutcome.Refused,HelperLifecyclePolicy.Plan(HelperLifecycleAction.ExplicitAppUninstall,null,Authority(),Owned()).Outcome);
        var target=Artifact(12,24,Index()); var pending=Initial() with { OptedIn=true,SerialFloor=24,Transaction=new(Guid.NewGuid(),Prior,target,BetaJournalPhase.Staged) };
        Assert.Equal(HelperLifecycleOutcome.Refused,HelperLifecyclePolicy.Plan(HelperLifecycleAction.ExplicitAppUninstall,pending,Authority(),Owned()).Outcome);
    }
    [Fact]
    public void ExplicitRotationRequiresNewSerialAboveBurnedFloorAndRetainsPriorEnrollment()
    {
        var current=WithBurnedFloor();byte[] replacement=Index('b');var newer=Artifact(12,26,replacement);
        var plan=HelperLifecyclePolicy.Plan(HelperLifecycleAction.ManualRotate,current,Authority(),Owned(),Candidate(newer,replacement));
        Assert.Equal(HelperLifecycleOutcome.RotationPlan,plan.Outcome);Assert.True(plan.RevokeProtectedConsentFirst);Assert.True(plan.RequireIndependentManualReEnrollment);Assert.True(plan.KeepPriorEnrollmentUntilVerifiedMigration);Assert.Equal(26,plan.MinimumRetainedSerialFloor);
        Assert.True(plan.RetainProtectedJournalAndAnchor);Assert.NotEmpty(plan.RemoveOwnedFiles);Assert.NotEmpty(plan.InstallExactFiles);Assert.True(plan.RemoveOwnedFilesOnlyAfterVerifiedMigration);
        foreach(var bad in new[]{Artifact(12,25,replacement),Artifact(10,26,replacement)})
            Assert.Equal(HelperLifecycleOutcome.Refused,HelperLifecyclePolicy.Plan(HelperLifecycleAction.ManualRotate,current,Authority(),Owned(),Candidate(bad,replacement)).Outcome);
        Assert.Equal(HelperLifecycleOutcome.Refused,HelperLifecyclePolicy.Plan(HelperLifecycleAction.ManualBootstrap,current,Authority(),Owned(),Candidate(newer,replacement)).Outcome);
        Assert.Equal(HelperLifecycleOutcome.Refused,HelperLifecyclePolicy.Plan(HelperLifecycleAction.ManualRotate,current,Authority(),Owned(),Candidate(newer,replacement) with { EnrolledKeySha256=Hex('9') }).Outcome);
    }
    [Fact]
    public void RestoreExactMissingHelperKeepsBurnedSerialAndNeverReplacesSameExistingHelper()
    {
        var current=WithBurnedFloor();var restore=HelperLifecyclePolicy.Plan(HelperLifecycleAction.ManualBootstrap,current,Authority(),Absent(),Candidate(Prior,Index()));
        Assert.Equal(HelperLifecycleOutcome.InstallPlan,restore.Outcome);Assert.Equal(25,restore.MinimumRetainedSerialFloor);Assert.True(restore.KeepPriorEnrollmentUntilVerifiedMigration);NoRemoval(restore);
        var existing=HelperLifecyclePolicy.Plan(HelperLifecycleAction.ManualBootstrap,current,Authority(),Owned(),Candidate(Prior,Index()));
        Assert.Equal(HelperLifecycleOutcome.NoHelperChange,existing.Outcome);Assert.Empty(existing.InstallExactFiles);NoRemoval(existing);
        var manualNewApp=Artifact(12,26,Index());var migration=HelperLifecyclePolicy.Plan(HelperLifecycleAction.ManualRotate,current,Authority(),Owned(),Candidate(manualNewApp,Index()));
        Assert.Equal(HelperLifecycleOutcome.RotationPlan,migration.Outcome);Assert.Empty(migration.InstallExactFiles);NoRemoval(migration);
    }
    [Fact]
    public void RetirementIsSeparateOwnerReviewAndNeverADeletionPlan()
    {
        var current=WithBurnedFloor();
        Assert.Equal(HelperLifecycleOutcome.Refused,HelperLifecyclePolicy.Plan(HelperLifecycleAction.RetireEnrollment,current,Authority(),Absent()).Outcome);
        var auth=Authority() with { IndependentRetirementApproval=true,VerifiedRetirementBackupAndLedger=true };
        Assert.Equal(HelperLifecycleOutcome.Refused,HelperLifecyclePolicy.Plan(HelperLifecycleAction.RetireEnrollment,current,auth,Owned()).Outcome);
        Assert.Equal(HelperLifecycleOutcome.Refused,HelperLifecyclePolicy.Plan(HelperLifecycleAction.RetireEnrollment,current with { OptedIn=true },auth,Absent()).Outcome);
        var review=HelperLifecyclePolicy.Plan(HelperLifecycleAction.RetireEnrollment,current,auth,Absent());
        Assert.Equal(HelperLifecycleOutcome.RetirementReviewOnly,review.Outcome);NoRemoval(review);Assert.True(review.RetainProtectedJournalAndAnchor);Assert.Equal(25,review.MinimumRetainedSerialFloor);
    }
}
