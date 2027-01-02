// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>Separate concrete protected exact prior recovery composition. No
/// caller package/version/path, no automatic downgrade/retry, no normal update
/// peer substitution. Requires actual fresh protected repair owner capability;
/// ordinary UAC/repair qualification keeps dispatch and maintenance disabled.</summary>
internal sealed class WindowsBetaRecoveryRuntime : IBetaProtectedInstallRuntime,IAsyncDisposable
{
    private readonly ProtectedBetaJournalStore _journal;
    private readonly BetaWindowsRecoveryMaintenanceLease _maintenance;
    private readonly BetaManualRecoveryIntent.Consent _consent;
    private readonly BetaPipeProcessProof.NormalHealthToken _health;
    private readonly ProtectedHelperClosure _helperClosure;
    private readonly ProtectedRetainedBetaPackage _previous;
    private readonly JournalArtifact _artifact;
    private readonly byte[] _pin;
    private readonly string _sid;
    private readonly uint _session;
    private readonly WindowsBetaInstallerExecutor _executor;
    private bool _claimed,_recovered,_started,_disposed;
    private static WindowsBetaRecoveryRuntime? _uncertain;

    private WindowsBetaRecoveryRuntime(ProtectedBetaJournalStore journal,BetaWindowsRecoveryMaintenanceLease maintenance,
        BetaManualRecoveryIntent.Consent consent,BetaPipeProcessProof.NormalHealthToken health,ProtectedHelperClosure helper,
        ProtectedRetainedBetaPackage previous,byte[] pin,string sid,uint session)
    { _journal=journal;_maintenance=maintenance;_consent=consent;_health=health;_helperClosure=helper;_previous=previous;_artifact=previous.Artifact;_pin=pin;_sid=sid;_session=session;_executor=new(journal,ExecutionBoundaryAsync); }

    internal static async Task<WindowsBetaRecoveryRuntime> CreateAfterAcceptedRepairExitAsync(ProtectedBetaJournalStore journal,
        BetaManualRepairPeer.AcceptedRepairExit exit,ReadOnlyMemory<byte> independentlyCompiledPin,CancellationToken ct=default)
    {
        if(!ProtectedBetaStage.IsElevatedAdminOrSystem()||!exit.Verify()||independentlyCompiledPin.Length is <1 or >2048||Volatile.Read(ref _uncertain) is not null||WindowsBetaInstallerExecutor.HasUnconfirmedExecution||BetaPipeProcessProof.NormalHealthToken.HasUnconfirmedHealth)throw new UnauthorizedAccessException("Exact repair evidence unavailable.");
        var head=BetaJournalCommit.Read(journal);var tx=head.State.Transaction;
        using var identity=WindowsIdentity.GetCurrent();using var process=Process.GetCurrentProcess();string sid=identity.User?.Value??throw new UnauthorizedAccessException("Repair owner unavailable.");uint session=checked((uint)process.SessionId);
        byte[] pin=independentlyCompiledPin.ToArray();
        if(tx is not {Phase:BetaJournalPhase.Installing or BetaJournalPhase.VerifiedInstalled}||tx.Id==Guid.Empty||exit.TransactionId!=tx.Id||exit.OwnerSid!=sid||exit.SessionId!=session||head.State.AuthorizedUserSid!=sid||session==0||!CryptographicOperations.FixedTimeEquals(SHA256.HashData(pin),Convert.FromHexString(head.State.PinnedKeySha256)))throw new UnauthorizedAccessException("Exact protected pending repair not eligible.");
        BetaPipeProcessProof.NormalHealthToken? health=null;ProtectedHelperClosure? helper=null;BetaWindowsRecoveryMaintenanceLease? maintenance=null;ProtectedRetainedBetaPackage? previous=null;
        try{
            health=exit.TakeHealthToken();var consent=exit.TakeConsent();if(!exit.MatchesOwner(health)||!health.MatchesProtectedOwner(sid,session))throw new UnauthorizedAccessException("Exact same protected repair owner required.");
            helper=ProtectedHelperClosure.Probe(head.State.HelperClosureSha256,head.State.HelperProtocol,ct);if(!helper.Identity.ExecutionEnabledClaim)throw new UnauthorizedAccessException("Helper explicitly disabled.");
            maintenance=BetaWindowsRecoveryMaintenanceLease.AcquireAfterExplicitRepairExit(tx.Id,exit);previous=await ProtectedRetainedBetaPackage.OpenPreviousEvidenceAsync(journal,head,pin,ct).ConfigureAwait(false);
            if(previous.Artifact!=tx.Previous||!maintenance.VerifyImmediatelyBeforeInstaller()||!RegistrationKnown(head)||BetaJournalCommit.Read(journal)!=head)throw new UnauthorizedAccessException("Exact retained previous or interrupted registered app unavailable.");
            return new(journal,maintenance,consent,health,helper,previous,pin,sid,session);
        }catch{if(previous is not null)await previous.DisposeAsync().ConfigureAwait(false);if(maintenance is not null)await maintenance.DisposeAsync().ConfigureAwait(false);health?.Dispose();helper?.Dispose();throw;}
    }
    private void RequireHead(BetaJournalReadResult head)
    { if(_disposed||BetaJournalCommit.Read(_journal)!=head||head.State.Transaction is not { } tx||tx.Id!=_maintenance.TransactionId||tx.Previous!=_artifact||head.State.AuthorizedUserSid!=_sid||!_health.MatchesProtectedOwner(_sid,_session)||head.State.HelperClosureSha256!=_helperClosure.ClosureSha256||head.State.HelperProtocol!=_helperClosure.Identity.Protocol)throw new UnauthorizedAccessException("Exact repair journal/owner changed."); }
    private bool HelperFresh(BetaJournalReadResult head,CancellationToken ct=default)
    {using var helper=ProtectedHelperClosure.Probe(head.State.HelperClosureSha256,head.State.HelperProtocol,ct);return helper.Identity.ExecutionEnabledClaim&&helper.Identity==_helperClosure.Identity&&helper.ClosureSha256==_helperClosure.ClosureSha256;}
    // Interrupted app can be incomplete, but the fixed native protected Inno
    // registration must still identify exact previous or target version. A
    // missing/unknown/foreign registration requires explicit manual bootstrap.
    private static bool RegistrationKnown(BetaJournalReadResult head)
    {
        if(head.State.Transaction is not { } tx)return false;var keys=new List<RegistryKey>();
        try{
            string pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify);string app=Path.Combine(pf,"Squadock");
            if(!Path.IsPathFullyQualified(app))return false;ProtectedInstalledClosure.OpenProtectedRegistration(keys);
            foreach(string version in new[]{tx.Previous.Version,tx.Target.Version})try{_=ProtectedInstalledClosure.VerifyRegistration(keys,app,version);return ProtectedInstalledClosure.VerifyRegistration(keys,app,version).Length>0;}catch(InvalidDataException){}
            return false;
        }catch(Exception){return false;}finally{foreach(var key in keys.AsEnumerable().Reverse())key.Dispose();}
    }
    private JournalAuthorization Authorization(BetaJournalReadResult head)
    {RequireHead(head);bool excluded=_maintenance.VerifyClientsExcluded(),owner=_health.MatchesProtectedOwner(_sid,_session);return new(head.State.Revision,head.State.InstallId,_sid,head.State.PinnedKeySha256,owner,owner,ProtectedBetaStage.IsElevatedAdminOrSystem(),excluded,excluded,_claimed?JournalMaintenance.OwnedByTransaction:JournalMaintenance.None,_claimed?_maintenance.TransactionId:null,new BetaHelperIdentity(head.State.HelperProtocol,head.State.HelperClosureSha256));}
    public BetaProtectedExecutionContext Observe(BetaJournalReadResult head,BetaProtectedExecutionPurpose purpose,JournalArtifact expectedPackage)
    {
        RequireHead(head);if(purpose!=BetaProtectedExecutionPurpose.Recovery||expectedPackage!=_artifact)throw new UnauthorizedAccessException("Only exact manually accepted prior recovery allowed.");
        bool helper=HelperFresh(head),excluded=_maintenance.VerifyImmediatelyBeforeInstaller(),registered=RegistrationKnown(head);
        JournalArtifact? prior=_previous.VerifyEvidenceAsync(head).GetAwaiter().GetResult()?_previous.Artifact:null;
        if(_recovered){using var installed=ProtectedInstalledClosure.Probe(head.State.InstallId,_artifact,_artifact.PayloadClosureSha256);registered=registered&&installed.Observation.EntireClosureVerified&&installed.Observation.Artifact==_artifact;}
        RequireHead(head);return new(Authorization(head)){RecoveryOwnerConsentVerified=true,ProtectedHelperEnrollmentAndClosureVerified=helper,ExactRegisteredInstallVerified=registered,AllSessionsKnownClear=excluded,CaptureRecordingAndOperationsInactive=excluded,AppOnlyPackageVerified=expectedPackage==_artifact,IndependentlyVerifiedRetainedPrevious=prior,AtomicInstallerMaintenanceHandoffVerified=_maintenance.AtomicInstallerHandoffVerified,PendingRestartKnownClear=WindowsBetaUpdateRuntime.PendingRestartClear()};
    }
    public JournalObservation ProbeInstalled(BetaJournalReadResult head,JournalArtifact expectedInstalled)
    {
        RequireHead(head);
        if(!_recovered){if(!RegistrationKnown(head))throw new UnauthorizedAccessException("Interrupted registered app identity unavailable.");return new(head.State.InstallId,null,false,false);}
        if(expectedInstalled!=_artifact)throw new UnauthorizedAccessException("Only retained prior health recovery allowed.");
        return _health.ProbeAsync(_journal,head,_artifact,_maintenance,HealthBoundaryAsync).GetAwaiter().GetResult();
    }
    private Task<bool> HealthBoundaryAsync(BetaJournalReadResult head,SafeProcessHandle? child,CancellationToken ct)
    {RequireHead(head);ct.ThrowIfCancellationRequested();return Task.FromResult(HelperFresh(head,ct)&&WindowsBetaUpdateRuntime.PendingRestartClear()&&(child is null?_maintenance.VerifyImmediatelyBeforeInstaller():_maintenance.VerifyForExactHealthProcess(_health,child)));}
    public async Task<JournalArtifact> ReverifyPackageAsync(BetaJournalReadResult head,BetaProtectedExecutionPurpose purpose,JournalArtifact expectedPackage,CancellationToken ct)
    {RequireHead(head);if(purpose!=BetaProtectedExecutionPurpose.Recovery||expectedPackage!=_artifact||!_maintenance.VerifyImmediatelyBeforeInstaller()||!HelperFresh(head,ct)||!await _previous.VerifyEvidenceAsync(head,ct).ConfigureAwait(false))throw new CryptographicException("Exact retained historical package unavailable.");RequireHead(head);return _artifact;}
    public Task<IBetaExecutionMaintenanceLease> AcquireMaintenanceAsync(Guid transactionId,CancellationToken ct)
    {ct.ThrowIfCancellationRequested();RequireHead(BetaJournalCommit.Read(_journal));if(_claimed||transactionId!=_maintenance.TransactionId||!_maintenance.VerifyImmediatelyBeforeInstaller())throw new UnauthorizedAccessException("Exact pre-held repair marker unavailable.");_claimed=true;return Task.FromResult<IBetaExecutionMaintenanceLease>(_maintenance);}
    public async Task<IBetaPreparedPackageLease> SealPackageAsync(BetaJournalReadResult head,BetaProtectedExecutionPurpose purpose,JournalArtifact expectedPackage,CancellationToken ct)
    {RequireHead(head);if(purpose!=BetaProtectedExecutionPurpose.Recovery||expectedPackage!=_artifact||!_claimed||!await _previous.VerifyEvidenceAsync(head,ct).ConfigureAwait(false)||!_maintenance.VerifyImmediatelyBeforeInstaller())throw new UnauthorizedAccessException("Exact recorded previous repair unavailable.");return await ProtectedRetainedBetaPackage.OpenRecoveryExecutionAsync(_journal,head,_pin,ct).ConfigureAwait(false);}
    public async Task<BetaInstallerCompletion> ExecuteAsync(BetaInstallerInvocation invocation,IBetaPreparedPackageLease package,IBetaExecutionMaintenanceLease maintenance,CancellationToken ct)
    {if(invocation.Purpose!=BetaProtectedExecutionPurpose.Recovery||invocation.Artifact!=_artifact||!ReferenceEquals(maintenance,_maintenance)||package is not ProtectedRetainedBetaPackage exactPackage)throw new UnauthorizedAccessException("Only exact retained repair execution allowed.");var result=await _executor.ExecuteAsync(invocation,exactPackage,_maintenance,ct).ConfigureAwait(false);_recovered=result.ExactLaunchedProcessVerified&&result.EntireSetupProcessTreeStopped&&result.ExitCode==0;return result;}
    private Task<bool> ExecutionBoundaryAsync(BetaJournalReadResult head,BetaInstallerInvocation invocation,CancellationToken ct)
    {ct.ThrowIfCancellationRequested();var context=Observe(head,invocation.Purpose,invocation.Artifact);return Task.FromResult(context.RecoveryOwnerConsentVerified&&context.ProtectedHelperEnrollmentAndClosureVerified&&context.ExactRegisteredInstallVerified&&context.AllSessionsKnownClear&&context.PendingRestartKnownClear&&context.AtomicInstallerMaintenanceHandoffVerified&&context.IndependentlyVerifiedRetainedPrevious==_artifact);}
    internal async Task<BetaExecutionDisposition> RunAsync(CancellationToken ct=default)
    {if(_started||_disposed)return BetaExecutionDisposition.Blocked;_started=true;if(!_maintenance.AtomicInstallerHandoffVerified)return BetaExecutionDisposition.Blocked;var engine=new BetaProtectedInstallOrchestrator(_journal,this);return await engine.RecoverExactPreviousAsync(_consent,ct).ConfigureAwait(false);}
    public async ValueTask DisposeAsync()
    {if(_disposed)return;if(WindowsBetaInstallerExecutor.HasUnconfirmedExecution||BetaPipeProcessProof.NormalHealthToken.HasUnconfirmedHealth){Interlocked.CompareExchange(ref _uncertain,this,null);return;}_disposed=true;await _previous.DisposeAsync().ConfigureAwait(false);await _maintenance.DisposeAsync().ConfigureAwait(false);_helperClosure.Dispose();_health.Dispose();_journal.Dispose();}
}
