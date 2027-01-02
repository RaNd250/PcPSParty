// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class BetaProtectedInstallOrchestratorTests
{
    private static readonly Guid InstallId=Guid.NewGuid(), Tx=Guid.NewGuid();
    private const string Sid="S-1-5-21-1-2-3-1000";
    private static string Hex(char ch,int length=64)=>new(ch,length);
    private static JournalArtifact Artifact(int version,long serial,char hash)=>new($"2027.1.{version}.0",$"v2027.1.{version}.0-beta.{serial}",serial,serial,
        Hex('a',40),100,Hex(hash),Hex('b'),Hex('c'),Hex('d'),2,Hex('f'));
    private static readonly JournalArtifact Prior=Artifact(11,23,'1'),Target=Artifact(12,24,'2');
    private static JournalAuthorization Auth(BetaJournalState state,bool owned=false)=>new(state.Revision,InstallId,Sid,state.PinnedKeySha256,true,true,true,true,true,
        owned?JournalMaintenance.OwnedByTransaction:JournalMaintenance.None,owned?Tx:null,new BetaHelperIdentity(state.HelperProtocol,state.HelperClosureSha256));
    private static JournalObservation Observation(JournalArtifact artifact)=>new(InstallId,artifact,true,true);
    private sealed class Store : IProtectedBetaJournalStore
    {
        private readonly List<ReadOnlyMemory<byte>> _frames=[];
        private long _revision;
        private string _head;
        public long? FailRevision;
        public bool TearOnFailure;
        public List<BetaJournalPhase?> Phases=[];
        public Store(bool interrupted=false)
        {
            var initial=BetaInstallJournal.Initialize(InstallId,Sid,Hex('e'),Prior);
            byte[] frame=BetaJournalCodec.EncodeInitial(initial); _frames.Add(frame); _head=BetaJournalCodec.ProposedFrameSha256(frame);
            Append(BetaInstallJournal.SetOptIn(initial,Auth(initial),true));
            if(interrupted)
            {
                var state=State; Append(BetaInstallJournal.Stage(state,Auth(state),Observation(Prior),Target,Tx));
                state=State; Append(BetaInstallJournal.BeginInstall(state,Auth(state,true),Observation(Prior),Target));
            }
        }
        public BetaJournalState State=>BetaJournalCommit.Read(this).State;
        public ProtectedJournalSnapshot Read()=>new(_frames.ToArray(),_revision,_head);
        public bool TryAppendAndAdvanceAnchor(long expectedRevision,string expectedHeadSha256,ReadOnlyMemory<byte> exactFrame,long newRevision,string newHeadSha256)
        {
            Assert.Equal(_revision,expectedRevision); Assert.Equal(_head,expectedHeadSha256); Assert.Equal(_revision+1,newRevision);
            if(FailRevision==newRevision) { if(TearOnFailure) _frames.Add(exactFrame.ToArray()); return false; }
            _frames.Add(exactFrame.ToArray()); _revision=newRevision; _head=newHeadSha256;
            Phases.Add(State.Transaction?.Phase); return true;
        }
        private void Append(BetaJournalState state)=>BetaJournalCommit.Commit(this,BetaJournalCommit.Read(this),state);
    }
    private sealed class Runtime(Store store) : IBetaProtectedInstallRuntime
    {
        public JournalArtifact? Installed=Prior;
        public JournalArtifact? RetainedTarget;
        public bool RetainTarget=true;
        public bool Healthy=true;
        public bool MaintenanceOwned;
        public bool Atomic=true,LeaseValid=true,ClosedProcess=true,ExactProcess=true;
        public int? Exit=0;
        public int ExecuteCalls,AcquireCalls,SealCalls,PackageChecks;
        public BetaInstallerInvocation? Invocation;
        public Maintenance? LastMaintenance;
        public Package? LastPackage;
        public Func<BetaJournalReadResult,BetaProtectedExecutionContext,BetaProtectedExecutionContext>? ChangeContext;
        public Func<BetaJournalReadResult,JournalArtifact,JournalObservation,JournalObservation>? ChangeProbe;
        public Func<BetaJournalReadResult,JournalArtifact,JournalArtifact>? ChangePackage;
        public Func<JournalArtifact,JournalArtifact>? ChangeSealedArtifact;
        public Action? OnLeaseVerify,OnExecute;
        public bool ThrowDuringExecute;
        public BetaInstallerCompletion? OverrideCompletion;
        public BetaProtectedExecutionContext Observe(BetaJournalReadResult head,BetaProtectedExecutionPurpose purpose,JournalArtifact expectedPackage)
        {
            Assert.Equal(BetaJournalCommit.Read(store),head);
            var ctx=new BetaProtectedExecutionContext(Auth(head.State,MaintenanceOwned))
            {
                ExitPhase=BetaLeasePhase.ExitObservedAndReverified,RecoveryOwnerConsentVerified=true,ProtectedHelperEnrollmentAndClosureVerified=true,
                ExactRegisteredInstallVerified=true,AllSessionsKnownClear=true,CaptureRecordingAndOperationsInactive=true,AppOnlyPackageVerified=true,
                IndependentlyVerifiedRetainedPrevious=head.State.Transaction?.Previous??head.State.Current,
                IndependentlyVerifiedRetainedTarget=RetainedTarget,
                AtomicInstallerMaintenanceHandoffVerified=Atomic,PendingRestartKnownClear=true
            };
            return ChangeContext?.Invoke(head,ctx)??ctx;
        }
        public JournalObservation ProbeInstalled(BetaJournalReadResult head,JournalArtifact expectedInstalled)
        {
            Assert.Equal(BetaJournalCommit.Read(store),head);
            var observed=new JournalObservation(InstallId,Installed,Healthy,Healthy);
            return ChangeProbe?.Invoke(head,expectedInstalled,observed)??observed;
        }
        public Task<JournalArtifact> ReverifyPackageAsync(BetaJournalReadResult head,BetaProtectedExecutionPurpose purpose,JournalArtifact expectedPackage,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); PackageChecks++; Assert.Equal(BetaJournalCommit.Read(store),head);
            if(purpose==BetaProtectedExecutionPurpose.Recovery) Assert.Equal(Prior,expectedPackage);
            else if(MaintenanceOwned && head.State.Transaction?.Phase==BetaJournalPhase.Staged && RetainTarget)
                RetainedTarget=expectedPackage;
            return Task.FromResult(ChangePackage?.Invoke(head,expectedPackage)??expectedPackage);
        }
        public Task<IBetaExecutionMaintenanceLease> AcquireMaintenanceAsync(Guid transactionId,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); AcquireCalls++; Assert.Equal(Tx,transactionId); Assert.NotNull(store.State.Transaction);
            MaintenanceOwned=true; LastMaintenance=new(this); return Task.FromResult<IBetaExecutionMaintenanceLease>(LastMaintenance);
        }
        public Task<IBetaPreparedPackageLease> SealPackageAsync(BetaJournalReadResult head,BetaProtectedExecutionPurpose purpose,JournalArtifact expectedPackage,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); SealCalls++; Assert.Equal(BetaJournalCommit.Read(store),head);
            Assert.Equal(purpose==BetaProtectedExecutionPurpose.Update?BetaJournalPhase.Installing:BetaJournalPhase.RollbackRecovery,head.State.Transaction!.Phase);
            LastPackage=new(this,ChangeSealedArtifact?.Invoke(expectedPackage)??expectedPackage); return Task.FromResult<IBetaPreparedPackageLease>(LastPackage);
        }
        public Task<BetaInstallerCompletion> ExecuteAsync(BetaInstallerInvocation invocation,IBetaPreparedPackageLease package,IBetaExecutionMaintenanceLease maintenance,CancellationToken ct)
        {
            ExecuteCalls++; Invocation=invocation; Assert.Equal(Tx,invocation.TransactionId);
            Assert.Equal(invocation.Purpose==BetaProtectedExecutionPurpose.Update?BetaJournalPhase.Installing:BetaJournalPhase.RollbackRecovery,store.State.Transaction!.Phase);
            Assert.Equal(invocation.Purpose==BetaProtectedExecutionPurpose.Update?Target:Prior,invocation.Artifact);
            Assert.Same(LastPackage,package); Assert.Same(LastMaintenance,maintenance);
            Assert.Equal(invocation.Artifact,package.Artifact); Assert.True(LastPackage!.Verified); Assert.True(MaintenanceOwned);
            Assert.Equal(new[]{"/SP-","/SILENT","/NORESTART","/NOCLOSEAPPLICATIONS","/NOFORCECLOSEAPPLICATIONS","/NORESTARTAPPLICATIONS","/RESTARTEXITCODE=3010"},invocation.Arguments);
            Assert.Throws<NotSupportedException>(()=>((IList<string>)invocation.Arguments)[0]="/FORCECLOSEAPPLICATIONS");
            OnExecute?.Invoke(); if(ThrowDuringExecute) throw new OperationCanceledException("synthetic interrupted executor");
            if(ClosedProcess&&ExactProcess&&Exit==0) { Installed=invocation.Artifact; Healthy=true; }
            return Task.FromResult(OverrideCompletion??new BetaInstallerCompletion(invocation.TransactionId,invocation.Purpose,invocation.Artifact,ExactProcess,ClosedProcess,Exit));
        }
        public sealed class Maintenance(Runtime owner) : IBetaExecutionMaintenanceLease
        {
            public Guid TransactionId=>Tx;
            public bool AtomicInstallerHandoffVerified=>owner.Atomic;
            public bool Disposed;
            public Task<bool> VerifyOwnedAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(!Disposed&&owner.MaintenanceOwned); }
            public ValueTask DisposeAsync() { Disposed=true; owner.MaintenanceOwned=false; return ValueTask.CompletedTask; }
        }
        public sealed class Package(Runtime owner,JournalArtifact artifact) : IBetaPreparedPackageLease
        {
            public JournalArtifact Artifact=>artifact;
            public bool Verified,Disposed;
            public Task<bool> VerifyFreshAsync(BetaJournalReadResult exactJournal,CancellationToken ct)
            { ct.ThrowIfCancellationRequested(); owner.OnLeaseVerify?.Invoke(); Verified=owner.LeaseValid&&!Disposed; return Task.FromResult(Verified); }
            public ValueTask DisposeAsync() { Disposed=true; return ValueTask.CompletedTask; }
        }
    }
    private static Task<BetaExecutionDisposition> Update(BetaProtectedInstallOrchestrator orchestrator,CancellationToken ct=default)=>
        orchestrator.InstallFreshAsync(Tx,Target,BetaLeasePhase.ExitObservedAndReverified,ct);

    private static BetaManualRecoveryIntent.Consent? RecoveryConsent(Store store)
    {
        var head=BetaJournalCommit.Read(store);
        if(head.State.Transaction?.Phase is not (BetaJournalPhase.Installing or BetaJournalPhase.VerifiedInstalled)) return null;
        var intent=new BetaManualRecoveryIntent(head);
        var owner=new BetaRecoveryOwnerObservation(Sid,42,1,true,true,true,true,true);
        Assert.Equal(BetaRecoveryFrame.Accepted,intent.Confirm(BetaRecoveryFrame.ConfirmExactPrevious,head,owner));
        Assert.True(intent.ReceiveFinalReceipt(BetaRecoveryFrame.FinalReceipt,head,owner,true));
        return intent.ObserveExit(head,owner,true,true,true);
    }

    [Fact]
    public async Task FreshInstallCommitsExactDurablePhasesAndIndependentHealthBeforeFinalize()
    {
        var store=new Store(); var runtime=new Runtime(store); var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
        Assert.Equal(BetaExecutionDisposition.Completed,await Update(orchestrator));
        Assert.Equal(new BetaJournalPhase?[]{null,BetaJournalPhase.Staged,BetaJournalPhase.Installing,BetaJournalPhase.VerifiedInstalled,null},store.Phases);
        Assert.Equal(Target,store.State.Current); Assert.Equal(Prior,store.State.HistoricalPrevious); Assert.Null(store.State.Transaction);
        Assert.Equal(Target.Serial,store.State.SerialFloor); Assert.Equal(1,runtime.ExecuteCalls);
        Assert.True(runtime.LastPackage!.Disposed); Assert.True(runtime.LastMaintenance!.Disposed);
    }
    [Fact]
    public async Task MissingFinalExitOrAnyUnsafeContextNeverStagesOrExecutes()
    {
        var store=new Store(); var runtime=new Runtime(store); var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
        Assert.Equal(BetaExecutionDisposition.Blocked,await orchestrator.InstallFreshAsync(Tx,Target,BetaLeasePhase.ExitIntentConfirmed));
        foreach(var change in new Func<BetaProtectedExecutionContext,BetaProtectedExecutionContext>[] {
            c=>c with { ExitPhase=BetaLeasePhase.ExitIntentConfirmed },c=>c with { ProtectedHelperEnrollmentAndClosureVerified=false },
            c=>c with { ExactRegisteredInstallVerified=false },c=>c with { AllSessionsKnownClear=false },c=>c with { CaptureRecordingAndOperationsInactive=false },
            c=>c with { AppOnlyPackageVerified=false },c=>c with { AtomicInstallerMaintenanceHandoffVerified=false },c=>c with { PendingRestartKnownClear=false },
            c=>c with { IndependentlyVerifiedRetainedPrevious=null },c=>c with { IndependentlyVerifiedRetainedPrevious=Prior with { InstallerSha256=Hex('9') } },
            c=>c with { Authorization=c.Authorization with { PartyInactive=false } },c=>c with { Authorization=c.Authorization with { AllClientsStopped=false } },
            c=>c with { Authorization=c.Authorization with { ExplicitUacApproved=false } },
            c=>c with { Authorization=c.Authorization with { IndependentlyVerifiedHelperIdentity=new BetaHelperIdentity(2,Hex('9')) } } })
        {
            runtime.ChangeContext=(_,c)=>change(c);
            Assert.Equal(BetaExecutionDisposition.Blocked,await Update(orchestrator)); Assert.Null(store.State.Transaction);
        }
        Assert.Equal(0,runtime.AcquireCalls); Assert.Equal(0,runtime.ExecuteCalls); Assert.Equal(Prior.Serial,store.State.SerialFloor);
    }
    [Theory]
    [InlineData(2,false)] [InlineData(3,false)] [InlineData(3,true)]
    public async Task DurableStageOrBeginFailureNeverInvokesExecutor(long revision,bool torn)
    {
        var store=new Store{ FailRevision=revision,TearOnFailure=torn }; var runtime=new Runtime(store); var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
        Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(orchestrator)); Assert.Equal(0,runtime.ExecuteCalls); Assert.Equal(0,runtime.SealCalls);
        if(torn) Assert.Throws<InvalidDataException>(()=>store.State);
        else if(revision==2) Assert.Null(store.State.Transaction);
        else Assert.Equal(BetaJournalPhase.Staged,store.State.Transaction!.Phase);
    }
    [Fact]
    public async Task PackageMismatchAndLeaseFailureDoNotExecuteOrReleaseBurnedFloor()
    {
        foreach(string mode in new[]{"before-stage","after-stage","sealed-identity","lease-invalid","new-client"})
        {
            var store=new Store(); var runtime=new Runtime(store); var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
            if(mode=="before-stage") runtime.ChangePackage=(_,a)=>a with { InstallerSha256=Hex('9') };
            if(mode=="after-stage") runtime.ChangePackage=(h,a)=>h.State.Transaction is null?a:a with { ManifestSha256=Hex('9') };
            if(mode=="sealed-identity") runtime.ChangeSealedArtifact=a=>a with { InstallerSize=a.InstallerSize+1 };
            if(mode=="lease-invalid") runtime.LeaseValid=false;
            if(mode=="new-client") runtime.OnLeaseVerify=()=>runtime.ChangeContext=(_,c)=>c with { AllSessionsKnownClear=false };
            Assert.Equal(mode=="before-stage"?BetaExecutionDisposition.Blocked:BetaExecutionDisposition.JournalNeedsInspection,await Update(orchestrator));
            Assert.Equal(0,runtime.ExecuteCalls);
            if(mode=="before-stage") { Assert.Null(store.State.Transaction); Assert.Equal(Prior.Serial,store.State.SerialFloor); }
            else { Assert.NotNull(store.State.Transaction); Assert.Equal(Target.Serial,store.State.SerialFloor); }
            if(runtime.LastPackage is not null) Assert.True(runtime.LastPackage.Disposed);
        }
    }
    [Theory]
    [InlineData(5,true,true,false)] [InlineData(3010,true,true,false)] [InlineData(null,false,true,true)] [InlineData(0,true,false,true)]
    public async Task FailedOrUnconfirmedProcessPreservesInstallingAndQuarantinesUnknownResources(int? exit,bool stopped,bool exact,bool retained)
    {
        var store=new Store(); var runtime=new Runtime(store){ Exit=exit,ClosedProcess=stopped,ExactProcess=exact };
        var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
        Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(orchestrator));
        Assert.Equal(BetaJournalPhase.Installing,store.State.Transaction!.Phase); Assert.Equal(Prior,store.State.Current);
        Assert.Equal(retained,orchestrator.HasUnconfirmedExecution); Assert.Equal(!retained,runtime.LastPackage!.Disposed); Assert.Equal(!retained,runtime.LastMaintenance!.Disposed);
        Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(orchestrator)); Assert.Equal(1,runtime.ExecuteCalls);
    }
    [Fact]
    public async Task CompletionWithWrongTransactionArtifactOrPurposeIsUnconfirmed()
    {
        foreach(var result in new[]{new BetaInstallerCompletion(Guid.NewGuid(),BetaProtectedExecutionPurpose.Update,Target,true,true,0),
            new BetaInstallerCompletion(Tx,BetaProtectedExecutionPurpose.Update,Prior,true,true,0),
            new BetaInstallerCompletion(Tx,BetaProtectedExecutionPurpose.Recovery,Target,true,true,0)})
        {
            var store=new Store(); var runtime=new Runtime(store){ OverrideCompletion=result };
            var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
            Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(orchestrator));
            Assert.True(orchestrator.HasUnconfirmedExecution); Assert.Equal(BetaJournalPhase.Installing,store.State.Transaction!.Phase);
            Assert.False(runtime.LastPackage!.Disposed); Assert.False(runtime.LastMaintenance!.Disposed);
        }
    }
    [Fact]
    public async Task ChangedJournalHeadAfterSealingRefusesExecution()
    {
        var store=new Store(); var runtime=new Runtime(store); var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
        runtime.OnLeaseVerify=()=>
        {
            // Synthetic concurrent trusted writer; orchestration must not use a
            // stale Installing head even if its own byte lease reports success.
            var head=BetaJournalCommit.Read(store);
            BetaJournalCommit.Commit(store,head,BetaInstallJournal.MarkInstalledVerified(head.State,Auth(head.State,true),Observation(Target)));
        };
        Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(orchestrator));
        Assert.Equal(0,runtime.ExecuteCalls); Assert.Equal(BetaJournalPhase.VerifiedInstalled,store.State.Transaction!.Phase);
    }

    [Fact]
    public async Task CancellationDuringExecutorKeepsHeldResourcesAndJournalWithoutRetry()
    {
        var store=new Store(); var runtime=new Runtime(store){ ThrowDuringExecute=true }; var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
        Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(orchestrator));
        Assert.Equal(BetaJournalPhase.Installing,store.State.Transaction!.Phase); Assert.True(orchestrator.HasUnconfirmedExecution);
        Assert.False(runtime.LastPackage!.Disposed); Assert.False(runtime.LastMaintenance!.Disposed); Assert.Equal(1,runtime.ExecuteCalls);
    }
    [Fact]
    public async Task CancellationBeforeOrAfterDurableBeginNeverInvokesExecutor()
    {
        var store=new Store(); var runtime=new Runtime(store); var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
        using(var alreadyCancelled=new CancellationTokenSource())
        {
            alreadyCancelled.Cancel(); Assert.Equal(BetaExecutionDisposition.Cancelled,await Update(orchestrator,alreadyCancelled.Token));
            Assert.Null(store.State.Transaction);
        }
        using var cancellation=new CancellationTokenSource(); runtime.OnLeaseVerify=cancellation.Cancel;
        Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(orchestrator,cancellation.Token));
        Assert.Equal(BetaJournalPhase.Installing,store.State.Transaction!.Phase); Assert.Equal(0,runtime.ExecuteCalls);
        Assert.True(runtime.LastPackage!.Disposed); Assert.True(runtime.LastMaintenance!.Disposed);
    }

    [Fact]
    public async Task ExitZeroNeedsExactClosureAtBothVerificationAndFinalization()
    {
        foreach(bool finalOnly in new[]{false,true})
        {
            var store=new Store(); var runtime=new Runtime(store); var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
            runtime.ChangeProbe=(h,a,o)=>a==Target && (!finalOnly || h.State.Transaction?.Phase==BetaJournalPhase.VerifiedInstalled)?o with { EntireClosureVerified=false }:o;
            Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(orchestrator));
            Assert.Equal(finalOnly?BetaJournalPhase.VerifiedInstalled:BetaJournalPhase.Installing,store.State.Transaction!.Phase);
            Assert.Equal(Prior,store.State.Current); Assert.Equal(1,runtime.ExecuteCalls); Assert.False(orchestrator.HasUnconfirmedExecution);
        }
    }
    [Fact]
    public async Task MaintenanceLossBeforeExecutionOrPostExitBlocksProgress()
    {
        var store=new Store(); var runtime=new Runtime(store); var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
        runtime.OnLeaseVerify=()=>runtime.MaintenanceOwned=false;
        Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(orchestrator)); Assert.Equal(0,runtime.ExecuteCalls);
        Assert.Equal(BetaJournalPhase.Installing,store.State.Transaction!.Phase);
        store=new Store(); runtime=new Runtime(store); orchestrator=new(store,runtime); runtime.OnExecute=()=>runtime.MaintenanceOwned=false;
        Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(orchestrator)); Assert.Equal(1,runtime.ExecuteCalls);
        Assert.Equal(BetaJournalPhase.Installing,store.State.Transaction!.Phase);
    }
    [Fact]
    public async Task ExplicitRecoveryOnlyExactPriorPackageAndNeverLowersSerial()
    {
        var store=new Store(interrupted:true); var runtime=new Runtime(store){ Installed=null,Healthy=false }; var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
        Assert.Equal(BetaExecutionDisposition.Blocked,await orchestrator.RecoverExactPreviousAsync(null)); Assert.Equal(0,runtime.ExecuteCalls);

        runtime.ChangeContext=(_,c)=>c with { RecoveryOwnerConsentVerified=false };
        Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await orchestrator.RecoverExactPreviousAsync(RecoveryConsent(store))); Assert.Equal(0,runtime.ExecuteCalls);
        runtime.ChangeContext=null; runtime.ChangePackage=(_,a)=>a with { InstallerSha256=Hex('9') };
        Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await orchestrator.RecoverExactPreviousAsync(RecoveryConsent(store))); Assert.Equal(0,runtime.ExecuteCalls);
        runtime.ChangePackage=null;
        Assert.Equal(BetaExecutionDisposition.Completed,await orchestrator.RecoverExactPreviousAsync(RecoveryConsent(store)));
        Assert.Equal(BetaProtectedExecutionPurpose.Recovery,runtime.Invocation!.Purpose); Assert.Equal(Prior,runtime.Invocation.Artifact);
        Assert.Equal(Prior,store.State.Current); Assert.Null(store.State.Transaction); Assert.Equal(Target.Serial,store.State.SerialFloor);
        Assert.Equal(new BetaJournalPhase?[]{null,BetaJournalPhase.Staged,BetaJournalPhase.Installing,BetaJournalPhase.RollbackRecovery,BetaJournalPhase.RecoveryVerified,null},store.Phases);
        Assert.Equal(BetaExecutionDisposition.Blocked,await orchestrator.RecoverExactPreviousAsync(RecoveryConsent(store))); Assert.Equal(1,runtime.ExecuteCalls);
    }
    [Fact]
    public async Task RetainedExactRecoveryMaterialMustStayVerifiedThroughMaintenanceAndBeforeExecution()
    {
        foreach(var phase in new[]{BetaJournalPhase.Staged,BetaJournalPhase.Installing})
        {
            var store=new Store(); var runtime=new Runtime(store); var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
            runtime.ChangeContext=(h,c)=>h.State.Transaction?.Phase==phase?c with { IndependentlyVerifiedRetainedPrevious=null }:c;
            Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(orchestrator));
            Assert.Equal(0,runtime.ExecuteCalls); Assert.Equal(phase,store.State.Transaction!.Phase);
            Assert.Equal(Target.Serial,store.State.SerialFloor);
        }
        var interrupted=new Store(interrupted:true); var recovery=new Runtime(interrupted); var recovered=new BetaProtectedInstallOrchestrator(interrupted,recovery);
        recovery.ChangeContext=(_,c)=>c with { IndependentlyVerifiedRetainedPrevious=Target };
        Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await recovered.RecoverExactPreviousAsync(RecoveryConsent(interrupted)));
        Assert.Equal(0,recovery.ExecuteCalls); Assert.Equal(BetaJournalPhase.Installing,interrupted.State.Transaction!.Phase);
    }

    [Fact]
    public async Task MissingOrMismatchedRetainedTargetBlocksBeginInstallAfterStage()
    {
        foreach(bool missing in new[]{true,false})
        {
            var store=new Store(); var runtime=new Runtime(store){RetainTarget=!missing};
            if(!missing) runtime.ChangeContext=(h,c)=>h.State.Transaction?.Phase==BetaJournalPhase.Staged
                ?c with { IndependentlyVerifiedRetainedTarget=Target with { InstallerSha256=Hex('9') } }:c;
            var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
            Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(orchestrator));
            Assert.Equal(BetaJournalPhase.Staged,store.State.Transaction!.Phase);
            Assert.Equal(0,runtime.SealCalls); Assert.Equal(0,runtime.ExecuteCalls);
        }
    }

    [Fact]
    public async Task LostRetainedTargetAfterBeginInstallPreventsSeal()
    {
        var store=new Store(); var runtime=new Runtime(store);
        runtime.ChangeContext=(h,c)=>h.State.Transaction?.Phase==BetaJournalPhase.Installing
            ?c with { IndependentlyVerifiedRetainedTarget=null }:c;
        Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(new(store,runtime)));
        Assert.Equal(BetaJournalPhase.Installing,store.State.Transaction!.Phase);
        Assert.Equal(0,runtime.SealCalls); Assert.Equal(0,runtime.ExecuteCalls);
    }

    [Fact]
    public async Task LostRetainedTargetAfterSealOrExecutionPreventsProgress()
    {
        foreach(bool afterExecution in new[]{false,true})
        {
            var store=new Store(); var runtime=new Runtime(store);
            if(afterExecution) runtime.OnExecute=()=>runtime.RetainedTarget=null;
            else runtime.OnLeaseVerify=()=>runtime.RetainedTarget=null;
            Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(new(store,runtime)));
            Assert.Equal(BetaJournalPhase.Installing,store.State.Transaction!.Phase);
            Assert.Equal(1,runtime.SealCalls); Assert.Equal(afterExecution?1:0,runtime.ExecuteCalls);
        }
    }

    [Fact]
    public async Task LostOrMismatchedRetainedTargetAfterVerificationPreventsFinalizeAndRecoveryDoesNotNeedIt()
    {
        foreach(JournalArtifact? bad in new JournalArtifact?[]{null,Prior})
        {
            var store=new Store(); var runtime=new Runtime(store);
            runtime.ChangeContext=(h,c)=>h.State.Transaction?.Phase==BetaJournalPhase.VerifiedInstalled
                ?c with { IndependentlyVerifiedRetainedTarget=bad }:c;
            Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await Update(new(store,runtime)));
            Assert.Equal(BetaJournalPhase.VerifiedInstalled,store.State.Transaction!.Phase);
            Assert.Equal(1,runtime.ExecuteCalls); Assert.Equal(Target, runtime.Installed);
            Assert.Equal(Target.Serial,store.State.SerialFloor);
        }
        var interrupted=new Store(interrupted:true); var recovery=new Runtime(interrupted){RetainTarget=false,Installed=null,Healthy=false};
        Assert.Equal(BetaExecutionDisposition.Completed,await new BetaProtectedInstallOrchestrator(interrupted,recovery).RecoverExactPreviousAsync(RecoveryConsent(interrupted)));
        Assert.Equal(Prior,interrupted.State.Current); Assert.Null(recovery.RetainedTarget);
    }

    private sealed class RecoveryClock : TimeProvider
    {
        private long _stamp;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>_stamp;
        public void Advance(TimeSpan span)=>_stamp+=span.Ticks;
    }
    private static readonly BetaRecoveryOwnerObservation Owner=new(Sid,42,1,true,true,true,true,true);

    [Fact]
    public void RecoveryCodecOnlyAcceptsFixedChallengeCorrelatedFrames()
    {
        byte[] nonce=Enumerable.Repeat((byte)7,BetaUpdateTransfer.ChallengeBytes).ToArray();
        foreach(var kind in Enum.GetValues<BetaRecoveryFrame>())
        {
            byte[] frame=BetaRecoveryIntentCodec.Encode(nonce,kind);
            Assert.Equal(BetaRecoveryIntentCodec.FrameBytes,frame.Length);
            Assert.Equal(kind,BetaRecoveryIntentCodec.Decode(frame,nonce));
            Assert.Throws<InvalidDataException>(()=>BetaRecoveryIntentCodec.Decode(frame[..^1],nonce));
            Assert.Throws<InvalidDataException>(()=>BetaRecoveryIntentCodec.Decode([..frame,0],nonce));
            frame[4]^=1; Assert.Throws<InvalidDataException>(()=>BetaRecoveryIntentCodec.Decode(frame,nonce));
        }
        Assert.Throws<InvalidDataException>(()=>BetaRecoveryIntentCodec.Encode(new byte[nonce.Length],BetaRecoveryFrame.ConfirmExactPrevious));
        Assert.Throws<InvalidDataException>(()=>BetaRecoveryIntentCodec.Encode(nonce,(BetaRecoveryFrame)255));
    }

    [Fact]
    public void RecoveryIntentRejectsMissingOwnerProofWrongHeadAndSkippedOrReplayedFrames()
    {
        var head=BetaJournalCommit.Read(new Store(interrupted:true));
        Assert.Throws<InvalidOperationException>(()=>new BetaManualRecoveryIntent(BetaJournalCommit.Read(new Store())));
        foreach(var bad in new[]{Owner with{OwnerSid="S-1-5-21-1-2-3-1001"},Owner with{RepairProcessId=0},Owner with{SessionId=0},
            Owner with{HeldExactProtectedRepairClientVerified=false},Owner with{HeldSameNormalUserVerified=false},Owner with{FreshInteractiveConfirmationVerified=false},
            Owner with{ExplicitFreshUacVerified=false},Owner with{ExactEnrolledElevatedHelperVerified=false}})
        {
            var intent=new BetaManualRecoveryIntent(head);
            Assert.Equal(BetaRecoveryFrame.Rejected,intent.Confirm(BetaRecoveryFrame.ConfirmExactPrevious,head,bad));
            Assert.Equal(BetaRecoveryFrame.Rejected,intent.Confirm(BetaRecoveryFrame.ConfirmExactPrevious,head,Owner));
        }
        var changed=head with{HeadSha256=Hex('9')};
        var stale=new BetaManualRecoveryIntent(head);
        Assert.Equal(BetaRecoveryFrame.Rejected,stale.Confirm(BetaRecoveryFrame.ConfirmExactPrevious,changed,Owner));
        var skipped=new BetaManualRecoveryIntent(head);
        Assert.False(skipped.ReceiveFinalReceipt(BetaRecoveryFrame.FinalReceipt,head,Owner,true));
        Assert.Null(skipped.ObserveExit(head,Owner,true,true,true));
        foreach(var wrong in new[]{Owner with{RepairProcessId=43},Owner with{SessionId=2},Owner with{FreshInteractiveConfirmationVerified=false}})
        {
            var intent=new BetaManualRecoveryIntent(head);
            Assert.Equal(BetaRecoveryFrame.Accepted,intent.Confirm(BetaRecoveryFrame.ConfirmExactPrevious,head,Owner));
            Assert.False(intent.ReceiveFinalReceipt(BetaRecoveryFrame.FinalReceipt,head,wrong,true));
            Assert.Null(intent.ObserveExit(head,Owner,true,true,true));
        }
        var replay=new BetaManualRecoveryIntent(head);
        Assert.Equal(BetaRecoveryFrame.Accepted,replay.Confirm(BetaRecoveryFrame.ConfirmExactPrevious,head,Owner));
        Assert.Equal(BetaRecoveryFrame.Rejected,replay.Confirm(BetaRecoveryFrame.ConfirmExactPrevious,head,Owner));
        Assert.Null(replay.ObserveExit(head,Owner,true,true,true));
    }

    [Fact]
    public void RecoveryIntentRequiresReceiptEofHeldExitAndIndependentMachineClear()
    {
        var head=BetaJournalCommit.Read(new Store(interrupted:true));
        foreach(var scenario in new[]{(true,false,true,true),(false,true,true,true),(true,true,false,true),(true,true,true,false)})
        {
            var (ack,eof,exit,clear)=scenario;
            var intent=new BetaManualRecoveryIntent(head);
            Assert.Equal(BetaRecoveryFrame.Accepted,intent.Confirm(BetaRecoveryFrame.ConfirmExactPrevious,head,Owner));
            Assert.Equal(ack,intent.ReceiveFinalReceipt(BetaRecoveryFrame.FinalReceipt,head,Owner,ack));
            Assert.Null(intent.ObserveExit(head,Owner,eof,exit,clear));
        }
        var clock=new RecoveryClock(); var expired=new BetaManualRecoveryIntent(head,clock);
        clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(BetaRecoveryFrame.Rejected,expired.Confirm(BetaRecoveryFrame.ConfirmExactPrevious,head,Owner));
        var revoked=new BetaManualRecoveryIntent(head);
        Assert.Equal(BetaRecoveryFrame.Accepted,revoked.Confirm(BetaRecoveryFrame.ConfirmExactPrevious,head,Owner));
        revoked.Abort(); Assert.False(revoked.ReceiveFinalReceipt(BetaRecoveryFrame.FinalReceipt,head,Owner,true));
    }

    [Fact]
    public async Task RecoveryConsentIsBoundToExactHeadExpiresAndIsSingleUseEvenAfterFailure()
    {
        var store=new Store(interrupted:true); var runtime=new Runtime(store){Installed=null,Healthy=false};
        var head=BetaJournalCommit.Read(store); var clock=new RecoveryClock();
        var intent=new BetaManualRecoveryIntent(head,clock);
        Assert.Equal(BetaRecoveryFrame.Accepted,intent.Confirm(BetaRecoveryFrame.ConfirmExactPrevious,head,Owner));
        Assert.True(intent.ReceiveFinalReceipt(BetaRecoveryFrame.FinalReceipt,head,Owner,true));
        var expired=intent.ObserveExit(head,Owner,true,true,true); Assert.NotNull(expired);
        Assert.Null(intent.ObserveExit(head,Owner,true,true,true));
        clock.Advance(TimeSpan.FromSeconds(31));
        var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
        Assert.Equal(BetaExecutionDisposition.Blocked,await orchestrator.RecoverExactPreviousAsync(expired));
        // A synthetically different protected journal has the same fixture
        // transaction identity and values, so change its journal state explicitly.
        var staleHead=head with{HeadSha256=Hex('9')};
        var stale=new BetaManualRecoveryIntent(staleHead);
        Assert.Equal(BetaRecoveryFrame.Accepted,stale.Confirm(BetaRecoveryFrame.ConfirmExactPrevious,staleHead,Owner));
        Assert.True(stale.ReceiveFinalReceipt(BetaRecoveryFrame.FinalReceipt,staleHead,Owner,true));
        Assert.Equal(BetaExecutionDisposition.Blocked,await orchestrator.RecoverExactPreviousAsync(stale.ObserveExit(staleHead,Owner,true,true,true)));
        var consent=RecoveryConsent(store);
        runtime.ChangeContext=(_,c)=>c with{RecoveryOwnerConsentVerified=false};
        Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await orchestrator.RecoverExactPreviousAsync(consent));
        runtime.ChangeContext=null;
        Assert.Equal(BetaExecutionDisposition.Blocked,await orchestrator.RecoverExactPreviousAsync(consent));
        Assert.Equal(0,runtime.ExecuteCalls);
        Assert.Equal(BetaExecutionDisposition.Completed,await orchestrator.RecoverExactPreviousAsync(RecoveryConsent(store)));
    }

    [Fact]
    public async Task FailedRecoveryNeverAutoRepeatsOrFinalizes()
    {
        var store=new Store(interrupted:true); var runtime=new Runtime(store){ Exit=5 }; var orchestrator=new BetaProtectedInstallOrchestrator(store,runtime);
        Assert.Equal(BetaExecutionDisposition.JournalNeedsInspection,await orchestrator.RecoverExactPreviousAsync(RecoveryConsent(store)));
        Assert.Equal(BetaJournalPhase.RollbackRecovery,store.State.Transaction!.Phase); Assert.Equal(Target.Serial,store.State.SerialFloor);
        Assert.Equal(BetaExecutionDisposition.Blocked,await orchestrator.RecoverExactPreviousAsync(RecoveryConsent(store))); Assert.Equal(1,runtime.ExecuteCalls);
    }
}
