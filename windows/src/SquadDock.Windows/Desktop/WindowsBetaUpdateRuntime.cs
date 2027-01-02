// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>Concrete composition of the normal update path. Every mutable
/// observation is rechecked from held machine-local evidence. The helper
/// entry point, production pin, manual enrollment and audited handoff are still
/// disabled. This class has no public path, generic executor, or recovery mode.</summary>
internal sealed class WindowsBetaUpdateRuntime : IBetaProtectedInstallRuntime,IAsyncDisposable
{
    private readonly ProtectedBetaJournalStore _journal;
    private readonly BetaWindowsMaintenanceLease _maintenance;
    private readonly BetaPipeProcessProof.NormalHealthToken _health;
    private readonly ProtectedHelperClosure _helperClosure;
    private readonly byte[] _pin,_manifest,_signature;
    private readonly BetaReleaseIdentity _release;
    private readonly JournalArtifact _artifact;
    private readonly string _sid;
    private readonly uint _session;
    private readonly WindowsBetaInstallerExecutor _executor;
    private ProtectedBetaStage? _stage;
    private ProtectedRetainedBetaPackage? _previous,_target;
    private bool _claimedMaintenance,_installedTarget,_disposed,_started;
    private static WindowsBetaUpdateRuntime? _uncertain;

    private WindowsBetaUpdateRuntime(ProtectedBetaJournalStore journal,BetaWindowsMaintenanceLease maintenance,
        BetaPipeProcessProof.NormalHealthToken health,ProtectedHelperClosure helperClosure,ProtectedBetaStage stage,
        byte[] pin,byte[] manifest,byte[] signature,BetaReleaseIdentity release,JournalArtifact artifact,string sid,uint session)
    {
        _journal=journal;_maintenance=maintenance;_health=health;_helperClosure=helperClosure;_stage=stage;
        _pin=pin;_manifest=manifest;_signature=signature;_release=release;_artifact=artifact;_sid=sid;_session=session;
        _executor=new WindowsBetaInstallerExecutor(journal,ExecutionBoundaryAsync);
    }

    // Trusted helper only. The caller transfers the already-authenticated stage,
    // protected writer, accepted exit and its associated normal health token on
    // success. No ordinary caller can choose an executable path or target serial.
    internal static async Task<WindowsBetaUpdateRuntime> CreateAfterAcceptedExitAsync(ProtectedBetaJournalStore journal,
        BetaAuthenticatedPipe.AcceptedVoluntaryExit exit,BetaPipeProcessProof.NormalHealthToken normalHealth,ProtectedBetaStage stage,
        ReadOnlyMemory<byte> pinnedSpki,ReadOnlyMemory<byte> originalManifest,ReadOnlyMemory<byte> originalSignature,
        BetaReleaseIdentity release,CancellationToken ct=default)
    {
        if(!ProtectedBetaStage.IsElevatedAdminOrSystem()||!exit.Verify()||pinnedSpki.Length is <1 or >2048||
            originalManifest.Length is <1 or >SignedBetaUpdate.MaxManifestBytes||originalSignature.Length is <1 or >SignedBetaUpdate.MaxSignatureBytes)
            throw new UnauthorizedAccessException("Authenticated protected update inputs unavailable.");
        var head=BetaJournalCommit.Read(journal);using var identity=WindowsIdentity.GetCurrent();using var process=Process.GetCurrentProcess();
        string sid=identity.User?.Value??throw new UnauthorizedAccessException("Missing elevated owner identity.");uint session=checked((uint)process.SessionId);
        if(head.State.Transaction is not null||!head.State.OptedIn||head.State.AuthorizedUserSid!=sid||session<=0||
            !exit.MatchesOwner(normalHealth)||!normalHealth.MatchesProtectedOwner(sid,session)||Volatile.Read(ref _uncertain) is not null)
            throw new UnauthorizedAccessException("Exact enrolled original owner is unavailable.");
        byte[] pin=pinnedSpki.ToArray(),manifest=originalManifest.ToArray(),signature=originalSignature.ToArray();
        if(!CryptographicOperations.FixedTimeEquals(SHA256.HashData(pin),Convert.FromHexString(head.State.PinnedKeySha256)))throw new CryptographicException("Installed release key differs from protected journal.");
        using var verifier=new SignedBetaUpdate(pin,new BetaHelperIdentity(head.State.HelperProtocol,head.State.HelperClosureSha256));
        if(!await stage.ReverifyBeforeJournalStageAsync(verifier,manifest,signature,release,()=>ReadIdleState(journal,head),ct).ConfigureAwait(false))throw new CryptographicException("Authenticated stage unavailable.");
        var artifact=JournalArtifact.FromVerifiedManifest(stage.Manifest,manifest,signature);
        ProtectedHelperClosure? helper=null;BetaWindowsMaintenanceLease? maintenance=null;ProtectedRetainedBetaPackage? previous=null;
        try{
            helper=ProtectedHelperClosure.Probe(head.State.HelperClosureSha256,head.State.HelperProtocol,ct);
            if(!helper.Identity.ExecutionEnabledClaim)throw new UnauthorizedAccessException("Protected helper is explicitly disabled.");
            maintenance=BetaWindowsMaintenanceLease.AcquireAfterAuthenticatedExit(Guid.NewGuid(),exit);
            previous=await ProtectedRetainedBetaPackage.OpenPreviousEvidenceAsync(journal,head,pin,ct).ConfigureAwait(false);
            if(previous.Artifact!=head.State.Current||!maintenance.VerifyImmediatelyBeforeInstaller()||BetaJournalCommit.Read(journal)!=head)throw new UnauthorizedAccessException("Post-exit protected state/previous package changed.");
            var runtime=new WindowsBetaUpdateRuntime(journal,maintenance,normalHealth,helper,stage,pin,manifest,signature,release,artifact,sid,session){_previous=previous};
            return runtime;
        }catch{if(previous is not null)await previous.DisposeAsync().ConfigureAwait(false);if(maintenance is not null)await maintenance.DisposeAsync().ConfigureAwait(false);helper?.Dispose();throw;}
    }

    private static ProtectedBetaInstallState ReadIdleState(ProtectedBetaJournalStore journal,BetaJournalReadResult head)
    { if(BetaJournalCommit.Read(journal)!=head||head.State.Transaction is not null)throw new InvalidOperationException("Idle protected journal changed.");var s=head.State;return new(s.Current.Version,s.SerialFloor,s.OptedIn,new BetaHelperIdentity(s.HelperProtocol,s.HelperClosureSha256)); }
    private void RequireHead(BetaJournalReadResult head)
    { if(_disposed||BetaJournalCommit.Read(_journal)!=head||head.State.AuthorizedUserSid!=_sid||!_health.MatchesProtectedOwner(_sid,_session)||head.State.HelperClosureSha256!=_helperClosure.ClosureSha256||head.State.HelperProtocol!=_helperClosure.Identity.Protocol)throw new UnauthorizedAccessException("Protected helper/owner/journal changed."); }
    private bool HelperFresh(BetaJournalReadResult head,CancellationToken ct=default)
    { using var proof=ProtectedHelperClosure.Probe(head.State.HelperClosureSha256,head.State.HelperProtocol,ct);return proof.Identity.ExecutionEnabledClaim&&proof.Identity==_helperClosure.Identity&&proof.ClosureSha256==_helperClosure.ClosureSha256; }
    internal static bool PendingRestartClear()
    {
        try{
            using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            using var component=machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            using var updates=machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            using var session=machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager",writable:false);
            if(component is not null||updates is not null||session is null)return false;
            return session.GetValue("PendingFileRenameOperations") is null&&session.GetValue("PendingFileRenameOperations2") is null;
        }catch(Exception){return false;}
    }
    private JournalAuthorization Authorization(BetaJournalReadResult head)
    {
        RequireHead(head);bool excluded=_maintenance.VerifyClientsExcluded();bool exactOwner=_health.MatchesProtectedOwner(_sid,_session);
        return new(head.State.Revision,head.State.InstallId,_sid,head.State.PinnedKeySha256,exactOwner,exactOwner,
            ProtectedBetaStage.IsElevatedAdminOrSystem(),excluded,excluded,_claimedMaintenance?JournalMaintenance.OwnedByTransaction:JournalMaintenance.None,
            _claimedMaintenance?_maintenance.TransactionId:null,new BetaHelperIdentity(head.State.HelperProtocol,head.State.HelperClosureSha256));
    }
    public BetaProtectedExecutionContext Observe(BetaJournalReadResult head,BetaProtectedExecutionPurpose purpose,JournalArtifact expectedPackage)
    {
        RequireHead(head);if(purpose!=BetaProtectedExecutionPurpose.Update||expectedPackage!=_artifact)throw new UnauthorizedAccessException("Only the accepted update candidate is allowed.");
        bool helper=HelperFresh(head),excluded=_maintenance.VerifyImmediatelyBeforeInstaller();
        JournalArtifact? prior=_previous is not null&&_previous.VerifyEvidenceAsync(head).GetAwaiter().GetResult()?_previous.Artifact:null;
        JournalArtifact? target=_target is not null&&_target.VerifyEvidenceAsync(head).GetAwaiter().GetResult()?_target.Artifact:null;
        JournalArtifact installed=_installedTarget?_artifact:head.State.Current;
        using var closure=ProtectedInstalledClosure.Probe(head.State.InstallId,installed,installed.PayloadClosureSha256);
        bool app=closure.Observation.EntireClosureVerified&&closure.Observation.Artifact==installed;
        RequireHead(head);
        return new(Authorization(head)){
            ExitPhase=BetaLeasePhase.ExitObservedAndReverified,ProtectedHelperEnrollmentAndClosureVerified=helper,
            ExactRegisteredInstallVerified=app,AllSessionsKnownClear=excluded,CaptureRecordingAndOperationsInactive=excluded,
            // Exact project-signed app package; enrolled helper closure is held
            // throughout and independently checked again. Signer/CI must review
            // installer app-only policy; arbitrary Authenticode absence is not trust.
            AppOnlyPackageVerified=expectedPackage==_artifact,IndependentlyVerifiedRetainedPrevious=prior,IndependentlyVerifiedRetainedTarget=target,
            AtomicInstallerMaintenanceHandoffVerified=_maintenance.AtomicInstallerHandoffVerified,PendingRestartKnownClear=PendingRestartClear()};
    }
    public JournalObservation ProbeInstalled(BetaJournalReadResult head,JournalArtifact expectedInstalled)
    {
        RequireHead(head);return _health.ProbeAsync(_journal,head,expectedInstalled,_maintenance,HealthBoundaryAsync).GetAwaiter().GetResult();
    }
    private Task<bool> HealthBoundaryAsync(BetaJournalReadResult head,SafeProcessHandle? exactSuspendedHealth,CancellationToken ct)
    {
        RequireHead(head);ct.ThrowIfCancellationRequested();
        return Task.FromResult(HelperFresh(head,ct)&&PendingRestartClear()&&(exactSuspendedHealth is null?_maintenance.VerifyImmediatelyBeforeInstaller():_maintenance.VerifyForExactHealthProcess(_health,exactSuspendedHealth)));
    }
    public async Task<JournalArtifact> ReverifyPackageAsync(BetaJournalReadResult head,BetaProtectedExecutionPurpose purpose,JournalArtifact expectedPackage,CancellationToken ct)
    {
        RequireHead(head);if(purpose!=BetaProtectedExecutionPurpose.Update||expectedPackage!=_artifact||_stage is null||!_maintenance.VerifyImmediatelyBeforeInstaller()||!HelperFresh(head,ct))throw new UnauthorizedAccessException("Accepted update stage unavailable.");
        if(head.State.Transaction is null)
        {
            using var verifier=new SignedBetaUpdate(_pin,new BetaHelperIdentity(head.State.HelperProtocol,head.State.HelperClosureSha256));
            if(!await _stage.ReverifyBeforeJournalStageAsync(verifier,_manifest,_signature,_release,()=>ReadIdleState(_journal,head),ct).ConfigureAwait(false))throw new CryptographicException("Stage changed.");
        }
        else{
            if(!_claimedMaintenance||head.State.Transaction.Id!=_maintenance.TransactionId||head.State.Transaction.Target!=_artifact)throw new UnauthorizedAccessException("Exact durable transaction maintenance unavailable.");
            _target??=await _stage.RetainPendingAsync(_journal,head,Authorization(head),_pin,_manifest,_signature,_release,ct).ConfigureAwait(false);
            if(_target.Artifact!=_artifact||!await _target.VerifyEvidenceAsync(head,ct).ConfigureAwait(false))throw new CryptographicException("Next current retained material unavailable.");
        }
        RequireHead(head);return _artifact;
    }
    public Task<IBetaExecutionMaintenanceLease> AcquireMaintenanceAsync(Guid transactionId,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();var head=BetaJournalCommit.Read(_journal);RequireHead(head);
        if(_claimedMaintenance||transactionId!=_maintenance.TransactionId||head.State.Transaction?.Id!=transactionId||!_maintenance.VerifyImmediatelyBeforeInstaller())throw new UnauthorizedAccessException("Exact pre-held transaction marker unavailable.");
        _claimedMaintenance=true;return Task.FromResult<IBetaExecutionMaintenanceLease>(_maintenance);
    }
    public async Task<IBetaPreparedPackageLease> SealPackageAsync(BetaJournalReadResult head,BetaProtectedExecutionPurpose purpose,JournalArtifact expectedPackage,CancellationToken ct)
    {
        RequireHead(head);if(purpose!=BetaProtectedExecutionPurpose.Update||expectedPackage!=_artifact||_stage is null||!_claimedMaintenance||_target is null||!await _target.VerifyEvidenceAsync(head,ct).ConfigureAwait(false)||!_maintenance.VerifyImmediatelyBeforeInstaller())throw new UnauthorizedAccessException("Exact update package/retention unavailable.");
        var sealedPackage=await ProtectedBetaUpdateExecutionLease.SealOwnedAsync(_stage,_journal,head,_pin,_manifest,_signature,_release,ct).ConfigureAwait(false);_stage=null;return sealedPackage;
    }
    public async Task<BetaInstallerCompletion> ExecuteAsync(BetaInstallerInvocation invocation,IBetaPreparedPackageLease package,IBetaExecutionMaintenanceLease maintenance,CancellationToken ct)
    {
        if(invocation.Purpose!=BetaProtectedExecutionPurpose.Update||invocation.Artifact!=_artifact||!ReferenceEquals(maintenance,_maintenance)||package is not ProtectedBetaUpdateExecutionLease exactPackage)throw new UnauthorizedAccessException("Only exact owned normal update execution is allowed.");
        var result=await _executor.ExecuteAsync(invocation,exactPackage,_maintenance,ct).ConfigureAwait(false);
        _installedTarget=result.ExactLaunchedProcessVerified&&result.EntireSetupProcessTreeStopped&&result.ExitCode==0;return result;
    }
    private Task<bool> ExecutionBoundaryAsync(BetaJournalReadResult head,BetaInstallerInvocation invocation,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();var context=Observe(head,invocation.Purpose,invocation.Artifact);
        return Task.FromResult(context.ProtectedHelperEnrollmentAndClosureVerified&&context.ExactRegisteredInstallVerified&&context.AllSessionsKnownClear&&context.PendingRestartKnownClear&&context.AtomicInstallerMaintenanceHandoffVerified&&context.IndependentlyVerifiedRetainedPrevious==head.State.Current&&context.IndependentlyVerifiedRetainedTarget==_artifact);
    }
    internal async Task<BetaExecutionDisposition> RunAsync(CancellationToken ct=default)
    {
        if(_started||_disposed)return BetaExecutionDisposition.Blocked;_started=true;
        // Activation independently gated even if someone calls this draft class.
        if(!_maintenance.AtomicInstallerHandoffVerified)return BetaExecutionDisposition.Blocked;
        var engine=new BetaProtectedInstallOrchestrator(_journal,this);return await engine.InstallFreshAsync(_maintenance.TransactionId,_artifact,BetaLeasePhase.ExitObservedAndReverified,ct).ConfigureAwait(false);
    }
    public async ValueTask DisposeAsync()
    {
        if(_disposed)return;
        if(WindowsBetaInstallerExecutor.HasUnconfirmedExecution||BetaPipeProcessProof.NormalHealthToken.HasUnconfirmedHealth){Interlocked.CompareExchange(ref _uncertain,this,null);return;}
        _disposed=true;_stage?.Dispose();if(_target is not null)await _target.DisposeAsync().ConfigureAwait(false);if(_previous is not null)await _previous.DisposeAsync().ConfigureAwait(false);
        await _maintenance.DisposeAsync().ConfigureAwait(false);_helperClosure.Dispose();_health.Dispose();_journal.Dispose();
    }
}
