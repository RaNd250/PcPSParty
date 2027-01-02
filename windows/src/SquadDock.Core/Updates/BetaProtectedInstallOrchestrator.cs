// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Updates;

public enum BetaProtectedExecutionPurpose { Update, Recovery }
public enum BetaExecutionDisposition { Blocked, Busy, Cancelled, JournalNeedsInspection, Completed }

/// <summary>Fresh local observations from a trusted helper, NOT IPC claims.
/// The helper must independently establish these from enrolled identity, held
/// process/maintenance handles, live all-session inspection and exact package.</summary>
public sealed record BetaProtectedExecutionContext(JournalAuthorization Authorization)
{
    public BetaLeasePhase ExitPhase { get; init; }
    public bool RecoveryOwnerConsentVerified { get; init; }
    public bool ProtectedHelperEnrollmentAndClosureVerified { get; init; }
    public bool ExactRegisteredInstallVerified { get; init; }
    public bool AllSessionsKnownClear { get; init; }
    public bool CaptureRecordingAndOperationsInactive { get; init; }
    public bool AppOnlyPackageVerified { get; init; }
    // Actual retained previous installer and historical signed metadata must
    // have been independently reauthenticated and hashed, not merely present
    // as a previous identity in the journal. Missing/mismatch blocks updates.
    public JournalArtifact? IndependentlyVerifiedRetainedPrevious { get; init; }
    // Before any install side effect, the exact authenticated update target
    // must also exist in the retained recovery store as the next current
    // package. A journal entry or the transient stage copy is insufficient.
    // Reverify independently through finalization; recovery uses prior only.
    public JournalArtifact? IndependentlyVerifiedRetainedTarget { get; init; }
    public bool AtomicInstallerMaintenanceHandoffVerified { get; init; }
    public bool PendingRestartKnownClear { get; init; }
}

/// <summary>Future machine-wide maintenance ownership. Handoff must already be
/// independently verified to preserve the app/installer cross-session exclusion
/// atomically; the existing Inno guard cannot simply be released before launch.</summary>
public interface IBetaExecutionMaintenanceLease : IAsyncDisposable
{
    Guid TransactionId { get; }
    bool AtomicInstallerHandoffVerified { get; }
    Task<bool> VerifyOwnedAsync(CancellationToken ct);
}

/// <summary>Opaque, exact protected executable package lease. The actual helper
/// must deny write/delete/replacement and reverify the signed bytes and protected
/// journal from held handles. No untrusted path is exposed by this contract.</summary>
public interface IBetaPreparedPackageLease : IAsyncDisposable
{
    JournalArtifact Artifact { get; }
    Task<bool> VerifyFreshAsync(BetaJournalReadResult exactJournal,CancellationToken ct);
}

/// <summary>Immutable fixed app-only Inno invocation policy, not a launch
/// permission. No caller path, arguments, working directory or restart action.</summary>
public sealed class BetaInstallerInvocation
{
    private static readonly IReadOnlyList<string> FixedArguments=Array.AsReadOnly(new[]{
        "/SP-", "/SILENT", "/NORESTART", "/NOCLOSEAPPLICATIONS", "/NOFORCECLOSEAPPLICATIONS", "/NORESTARTAPPLICATIONS", "/RESTARTEXITCODE=3010" });
    public Guid TransactionId { get; }
    public BetaProtectedExecutionPurpose Purpose { get; }
    public JournalArtifact Artifact { get; }
    public IReadOnlyList<string> Arguments=>FixedArguments;
    internal BetaInstallerInvocation(Guid transactionId,BetaProtectedExecutionPurpose purpose,JournalArtifact artifact)
    { TransactionId=transactionId; Purpose=purpose; Artifact=artifact; }
}

/// <summary>Independent observation of the EXACT launched process and complete
/// Inno setup process tree, not merely a bootstrap exit code. Nonzero/unknown
/// exit, restart required or unconfirmed process tree never means success.</summary>
public sealed record BetaInstallerCompletion(Guid TransactionId,BetaProtectedExecutionPurpose Purpose,JournalArtifact Artifact,
    bool ExactLaunchedProcessVerified,bool EntireSetupProcessTreeStopped,int? ExitCode);

/// <summary>Unwired privileged execution ports. No production implementation is
/// provided. A future adapter must derive all observations independently, keep
/// handles alive and reverify package + maintenance + idle/all-session exclusion
/// immediately at the actual invocation boundary. Tests use synthetic fakes only.</summary>
public interface IBetaProtectedInstallRuntime
{
    BetaProtectedExecutionContext Observe(BetaJournalReadResult exactHead,BetaProtectedExecutionPurpose purpose,JournalArtifact expectedPackage);
    JournalObservation ProbeInstalled(BetaJournalReadResult exactHead,JournalArtifact expectedInstalled);
    // Update before Stage: reverify fresh protected copy against current state;
    // after Stage and maintenance acquisition: independently reverify exact
    // recorded pending target and retain its authenticated recovery material
    // before returning. Observe must freshly verify that retained target.
    // Recovery:
    // reauthenticate exact retained historical signed bytes and installer hash.
    Task<JournalArtifact> ReverifyPackageAsync(BetaJournalReadResult exactHead,BetaProtectedExecutionPurpose purpose,JournalArtifact expectedPackage,CancellationToken ct);
    Task<IBetaExecutionMaintenanceLease> AcquireMaintenanceAsync(Guid transactionId,CancellationToken ct);
    Task<IBetaPreparedPackageLease> SealPackageAsync(BetaJournalReadResult exactHead,BetaProtectedExecutionPurpose purpose,JournalArtifact expectedPackage,CancellationToken ct);
    Task<BetaInstallerCompletion> ExecuteAsync(BetaInstallerInvocation invocation,IBetaPreparedPackageLease package,
        IBetaExecutionMaintenanceLease maintenance,CancellationToken ct);
}

/// <summary>Draft testable transaction orchestration only. The existing journal
/// remains authoritative and every phase transition is durably appended/read back
/// before the corresponding action. Never launches a process itself, never
/// auto-resumes after a crash, never automatically retries or rolls back. The
/// production helper adapter, actual maintenance handoff, installer and recovery
/// execution remain unimplemented/unwired.</summary>
public sealed class BetaProtectedInstallOrchestrator(IProtectedBetaJournalStore journal,IBetaProtectedInstallRuntime runtime)
{
    private readonly SemaphoreSlim _single=new(1,1);
    // If the executor may still have a running process, do NOT release package
    // or maintenance ownership. Future helper supervision must retain this
    // owner until independent process completion/inspection; no auto release.
    private IBetaExecutionMaintenanceLease? _unconfirmedMaintenance;
    private IBetaPreparedPackageLease? _unconfirmedPackage;
    public bool HasUnconfirmedExecution=>_unconfirmedMaintenance is not null || _unconfirmedPackage is not null;

    public Task<BetaExecutionDisposition> InstallFreshAsync(Guid transactionId,JournalArtifact candidate,BetaLeasePhase observedExit,CancellationToken ct=default)
    {
        if(observedExit!=BetaLeasePhase.ExitObservedAndReverified || transactionId==Guid.Empty) return Task.FromResult(BetaExecutionDisposition.Blocked);
        return RunAsync(BetaProtectedExecutionPurpose.Update,transactionId,candidate,ct);
    }

    public Task<BetaExecutionDisposition> RecoverExactPreviousAsync(BetaManualRecoveryIntent.Consent? ownerConsent,CancellationToken ct=default)
    {
        if(ownerConsent is null) return Task.FromResult(BetaExecutionDisposition.Blocked);
        return RunAsync(BetaProtectedExecutionPurpose.Recovery,ownerConsent.TransactionId,null,ct,ownerConsent);
    }

    private async Task<BetaExecutionDisposition> RunAsync(BetaProtectedExecutionPurpose purpose,Guid transactionId,JournalArtifact? candidate,CancellationToken ct,BetaManualRecoveryIntent.Consent? recoveryConsent=null)
    {
        if(ct.IsCancellationRequested) return BetaExecutionDisposition.Cancelled;
        if(!await _single.WaitAsync(0).ConfigureAwait(false)) return BetaExecutionDisposition.Busy;
        bool journalMutationAttempted=false, pendingJournalKnown=false,executionAttempted=false,exactProcessTreeStopped=false;
        IBetaExecutionMaintenanceLease? maintenance=null; IBetaPreparedPackageLease? package=null;
        BetaExecutionDisposition disposition=BetaExecutionDisposition.Blocked;
        try
        {
            if(HasUnconfirmedExecution) return BetaExecutionDisposition.JournalNeedsInspection;
            ct.ThrowIfCancellationRequested();
            var head=BetaJournalCommit.Read(journal); pendingJournalKnown=head.State.Transaction is not null;
            // Consume only once against the live exact protected head. Stale
            // consent is never retried or retargeted to a different transaction.
            if(purpose==BetaProtectedExecutionPurpose.Recovery && !(recoveryConsent?.Consume(head)??false))
                return BetaExecutionDisposition.Blocked;
            JournalArtifact artifact;
            if(purpose==BetaProtectedExecutionPurpose.Update)
            {
                // A restart/pending transaction is never implicitly resumed.
                if(head.State.Transaction is not null || candidate is null) return BetaExecutionDisposition.JournalNeedsInspection;
                if(!head.State.OptedIn) return BetaExecutionDisposition.Blocked;
                artifact=candidate;
                var auth=RequireContext(head,purpose,artifact,JournalMaintenance.None,null);
                var installed=runtime.ProbeInstalled(head,head.State.Current);
                RequireExactInstalled(installed,head.State.InstallId,head.State.Current);
                await RequirePackageAsync(head,purpose,artifact,ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested(); RequireHead(head);
                auth=RequireContext(head,purpose,artifact,JournalMaintenance.None,null);
                installed=runtime.ProbeInstalled(head,head.State.Current);
                RequireExactInstalled(installed,head.State.InstallId,head.State.Current);
                auth=RequireContext(head,purpose,artifact,JournalMaintenance.None,null);
                ct.ThrowIfCancellationRequested(); RequireHead(head);
                // Burn serial and retain exact previous/target only after actual
                // exit/all clients stopped and fresh protected-copy verification.
                var staged=BetaInstallJournal.Stage(head.State,auth,installed,artifact,transactionId);
                journalMutationAttempted=true; head=BetaJournalCommit.Commit(journal,head,staged);
            }
            else
            {
                // Explicit recovery is restricted to this exact recorded prior
                // package and transaction; no arbitrary downgrade or resume.
                if(head.State.Transaction is not { Phase:BetaJournalPhase.Installing or BetaJournalPhase.VerifiedInstalled } tx || tx.Id!=transactionId)
                    return BetaExecutionDisposition.JournalNeedsInspection;
                artifact=tx.Previous;
                RequireContext(head,purpose,artifact,JournalMaintenance.None,null);
                await RequirePackageAsync(head,purpose,artifact,ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested(); RequireHead(head);
            maintenance=await runtime.AcquireMaintenanceAsync(transactionId,ct).ConfigureAwait(false);
            await RequireMaintenanceAsync(maintenance,transactionId,ct).ConfigureAwait(false);
            RequireHead(head);
            await RequirePackageAsync(head,purpose,artifact,ct).ConfigureAwait(false);
            await RequireMaintenanceAsync(maintenance,transactionId,ct).ConfigureAwait(false);
            var authorized=RequireContext(head,purpose,artifact,JournalMaintenance.OwnedByTransaction,transactionId);
            var observed=runtime.ProbeInstalled(head,head.State.Current);
            await RequireMaintenanceAsync(maintenance,transactionId,ct).ConfigureAwait(false);
            authorized=RequireContext(head,purpose,artifact,JournalMaintenance.OwnedByTransaction,transactionId);
            ct.ThrowIfCancellationRequested(); RequireHead(head);
            BetaJournalState start;
            if(purpose==BetaProtectedExecutionPurpose.Update)
            {
                RequireExactInstalled(observed,head.State.InstallId,head.State.Current);
                start=BetaInstallJournal.BeginInstall(head.State,authorized,observed,artifact);
            }
            else
            {
                if(observed.InstallId!=head.State.InstallId) throw new InvalidOperationException("Recovery install identity is unknown.");
                start=BetaInstallJournal.BeginRecovery(head.State,authorized,observed.InstallId,artifact);
            }
            // Durable Installing/RollbackRecovery commit is a prerequisite, not
            // execution permission. Commit's exact anchor readback must succeed.
            journalMutationAttempted=true; head=BetaJournalCommit.Commit(journal,head,start);
            // The durable Installing transition is not evidence that the next
            // recovery package is still retained. Check again before sealing.
            RequireContext(head,purpose,artifact,JournalMaintenance.OwnedByTransaction,transactionId);
            package=await runtime.SealPackageAsync(head,purpose,artifact,ct).ConfigureAwait(false);
            if(package is null || package.Artifact!=artifact || !await package.VerifyFreshAsync(head,ct).ConfigureAwait(false))
                throw new InvalidOperationException("Exact sealed package lease unavailable.");
            await RequireMaintenanceAsync(maintenance,transactionId,ct).ConfigureAwait(false);
            RequireContext(head,purpose,artifact,JournalMaintenance.OwnedByTransaction,transactionId);
            RequireHead(head); ct.ThrowIfCancellationRequested();
            // The future executor must also reverify the exact package lease,
            // maintenance ownership and gate immediately before its OS call.
            executionAttempted=true;
            var result=await runtime.ExecuteAsync(new BetaInstallerInvocation(transactionId,purpose,artifact),package,maintenance,ct).ConfigureAwait(false);
            exactProcessTreeStopped=result is not null && result.TransactionId==transactionId && result.Purpose==purpose && result.Artifact==artifact &&
                result.ExactLaunchedProcessVerified && result.EntireSetupProcessTreeStopped;
            if(!exactProcessTreeStopped || result!.ExitCode!=0) throw new InvalidOperationException("Installer result failed or is unconfirmed; inspect existing journal.");
            ct.ThrowIfCancellationRequested(); RequireHead(head);
            // Exit code zero alone is NOT success. Independently measure the exact
            // installed closure and health, no pending reboot and live idle gates.
            await RequireMaintenanceAsync(maintenance,transactionId,ct).ConfigureAwait(false);
            var after=runtime.ProbeInstalled(head,artifact); RequireExactInstalled(after,head.State.InstallId,artifact);
            authorized=RequireContext(head,purpose,artifact,JournalMaintenance.OwnedByTransaction,transactionId);
            ct.ThrowIfCancellationRequested(); RequireHead(head);
            var verified=purpose==BetaProtectedExecutionPurpose.Update?BetaInstallJournal.MarkInstalledVerified(head.State,authorized,after):
                BetaInstallJournal.MarkRecoveryVerified(head.State,authorized,after);
            head=BetaJournalCommit.Commit(journal,head,verified);
            // Re-read and independently probe again before finalizing. Preserve
            // VerifiedInstalled/RecoveryVerified if any last gate fails.
            await RequireMaintenanceAsync(maintenance,transactionId,ct).ConfigureAwait(false);
            after=runtime.ProbeInstalled(head,artifact); RequireExactInstalled(after,head.State.InstallId,artifact);
            authorized=RequireContext(head,purpose,artifact,JournalMaintenance.OwnedByTransaction,transactionId);
            ct.ThrowIfCancellationRequested(); RequireHead(head);
            var finalized=purpose==BetaProtectedExecutionPurpose.Update?BetaInstallJournal.FinalizeInstalled(head.State,authorized,after):
                BetaInstallJournal.FinalizeRecovery(head.State,authorized,after);
            _=BetaJournalCommit.Commit(journal,head,finalized);
            disposition=BetaExecutionDisposition.Completed;
        }
        catch(OperationCanceledException) { disposition=(journalMutationAttempted || pendingJournalKnown)?BetaExecutionDisposition.JournalNeedsInspection:BetaExecutionDisposition.Cancelled; }
        catch(Exception) { disposition=(journalMutationAttempted || pendingJournalKnown)?BetaExecutionDisposition.JournalNeedsInspection:BetaExecutionDisposition.Blocked; }
        finally
        {
            try
            {
                if(executionAttempted && !exactProcessTreeStopped)
                {
                    // Do not tear down guards or protected package while actual
                    // installer state is unknown. A real helper must supervise
                    // this owner/handles until a trusted recovery decision.
                    _unconfirmedMaintenance=maintenance; _unconfirmedPackage=package;
                    disposition=BetaExecutionDisposition.JournalNeedsInspection;
                }
                else
                {
                    if(package is not null)
                    {
                        try { await package.DisposeAsync().ConfigureAwait(false); }
                        catch(Exception) { _unconfirmedPackage=package; disposition=BetaExecutionDisposition.JournalNeedsInspection; }
                    }
                    if(maintenance is not null)
                    {
                        try { await maintenance.DisposeAsync().ConfigureAwait(false); }
                        catch(Exception) { _unconfirmedMaintenance=maintenance; disposition=BetaExecutionDisposition.JournalNeedsInspection; }
                    }
                }
            }
            catch(Exception) { disposition=BetaExecutionDisposition.JournalNeedsInspection; }
            finally { _single.Release(); }
        }
        return disposition;
    }

    private void RequireHead(BetaJournalReadResult expected)
    {
        if(BetaJournalCommit.Read(journal)!=expected) throw new InvalidOperationException("Protected journal changed during execution decision.");
    }
    private JournalAuthorization RequireContext(BetaJournalReadResult head,BetaProtectedExecutionPurpose purpose,JournalArtifact artifact,
        JournalMaintenance expectedMaintenance,Guid? transactionId)
    {
        var context=runtime.Observe(head,purpose,artifact); var auth=context.Authorization; var state=head.State;
        if(!context.ProtectedHelperEnrollmentAndClosureVerified || !context.ExactRegisteredInstallVerified || !context.AllSessionsKnownClear ||
            !context.CaptureRecordingAndOperationsInactive || !context.AppOnlyPackageVerified || !context.AtomicInstallerMaintenanceHandoffVerified || !context.PendingRestartKnownClear ||
            context.IndependentlyVerifiedRetainedPrevious!=(state.Transaction?.Previous??state.Current) ||
            (purpose==BetaProtectedExecutionPurpose.Update && expectedMaintenance==JournalMaintenance.OwnedByTransaction &&
                (state.Transaction?.Phase is not (BetaJournalPhase.Staged or BetaJournalPhase.Installing or BetaJournalPhase.VerifiedInstalled) ||
                 context.IndependentlyVerifiedRetainedTarget!=artifact || state.Transaction.Target!=artifact)) ||
            auth.ExpectedRevision!=state.Revision || auth.InstallId!=state.InstallId || auth.UserSid!=state.AuthorizedUserSid || auth.PinnedKeySha256!=state.PinnedKeySha256 ||
            auth.IndependentlyVerifiedHelperIdentity!=new BetaHelperIdentity(state.HelperProtocol,state.HelperClosureSha256) ||
            artifact.HelperProtocol!=state.HelperProtocol || artifact.HelperClosureSha256!=state.HelperClosureSha256 ||
            !auth.VerifiedSameNormalUser || !auth.ExplicitUacApproved || !auth.ElevatedTrustedHelper || !auth.AllClientsStopped || !auth.PartyInactive ||
            auth.Maintenance!=expectedMaintenance || auth.MaintenanceTransactionId!=transactionId ||
            (purpose==BetaProtectedExecutionPurpose.Update ? !state.OptedIn || context.ExitPhase!=BetaLeasePhase.ExitObservedAndReverified : !context.RecoveryOwnerConsentVerified))
            throw new InvalidOperationException("Protected install context is unknown, busy or unauthorized.");
        return auth;
    }
    private async Task RequirePackageAsync(BetaJournalReadResult head,BetaProtectedExecutionPurpose purpose,JournalArtifact expected,CancellationToken ct)
    {
        if(await runtime.ReverifyPackageAsync(head,purpose,expected,ct).ConfigureAwait(false)!=expected)
            throw new InvalidDataException("Fresh authenticated package does not match exact expected identity.");
        ct.ThrowIfCancellationRequested(); RequireHead(head);
    }
    private static async Task RequireMaintenanceAsync(IBetaExecutionMaintenanceLease lease,Guid transactionId,CancellationToken ct)
    {
        if(lease is null || lease.TransactionId!=transactionId || !lease.AtomicInstallerHandoffVerified || !await lease.VerifyOwnedAsync(ct).ConfigureAwait(false))
            throw new InvalidOperationException("Protected transaction maintenance ownership is unavailable.");
        ct.ThrowIfCancellationRequested();
    }
    private static void RequireExactInstalled(JournalObservation observed,Guid id,JournalArtifact artifact)
    {
        if(observed.InstallId!=id || !observed.EntireClosureVerified || !observed.Healthy || observed.Artifact!=artifact)
            throw new InvalidOperationException("Installed payload closure or health was not independently verified.");
    }
}
