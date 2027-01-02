// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>Separate UNWIRED recovery transport admission. Holds the exact
/// expected normal repair and elevated helper process objects, same owner and
/// session, independent enrolled closure, protected full pending journal head.
/// No IPC claim is accepted as UAC approval. Positive repair consent is behind a hard-disabled
/// explicit two-dialog/held-exit ceremony; no installer permit is minted.</summary>
internal sealed class BetaManualRepairPeer : IDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly BetaPipeProcessProof _elevated,_repair;
    private readonly ProtectedHelperClosure _closure;
    private readonly ProtectedBetaJournalStore _journal;
    private readonly BetaJournalReadResult _head;
    private readonly byte[] _challenge;
    private bool _disposed;
    private int _acceptedExitAvailable;
    private BetaManualRepairPeer(NamedPipeClientStream pipe,BetaPipeProcessProof elevated,BetaPipeProcessProof repair,
        ProtectedHelperClosure closure,ProtectedBetaJournalStore journal,BetaJournalReadResult head,BetaPipeCorrelation correlation)
    {
        _pipe=pipe;_elevated=elevated;_repair=repair;_closure=closure;_journal=journal;_head=head;
        _challenge=BetaRecoveryIntentCodec.HeadBoundChallenge(correlation,head.HeadSha256);
    }
    // A real fixed runas launcher must supply the actual held normal repair
    // process object, not a received numeric PID. Dispatch remains disabled.
    internal static BetaManualRepairPeer ConnectElevated(BetaPipeCorrelation correlation,SafeProcessHandle expectedRepair,ProtectedBetaJournalStore journal)
        => ConnectElevatedCore(correlation,expectedRepair,journal);
    internal static BetaManualRepairPeer ConnectElevatedFromKernelRepairPeer(BetaPipeCorrelation correlation,ProtectedBetaJournalStore journal)
        => ConnectElevatedCore(correlation,null,journal);
    private static BetaManualRepairPeer ConnectElevatedCore(BetaPipeCorrelation correlation,SafeProcessHandle? expectedRepair,ProtectedBetaJournalStore journal)
    {
        if(!correlation.IsManualRepair) throw new UnauthorizedAccessException("Update correlation cannot enter repair transport.");
        var local=BetaPipeProcessProof.HoldCurrent(BetaPipePeerRole.ElevatedInteractiveAdministrator);
        BetaPipeProcessProof? repair=null; ProtectedHelperClosure? closure=null; NamedPipeClientStream? pipe=null;
        try
        {
            var head=BetaJournalCommit.Read(journal);
            if(head.State.Transaction?.Phase is not (BetaJournalPhase.Installing or BetaJournalPhase.VerifiedInstalled) ||
                head.State.AuthorizedUserSid!=local.Expectation.AuthorizedNormalSid)
                throw new UnauthorizedAccessException("No eligible pending repair for this owner.");
            closure=ProtectedHelperClosure.Probe(head.State.HelperClosureSha256,head.State.HelperProtocol);
            if(!closure.Identity.ExecutionEnabledClaim) throw new UnauthorizedAccessException("Enrolled repair helper disabled.");
            pipe=BetaPipeNative.ConnectClient(correlation,local.Expectation.AuthorizedNormalSid);
            uint KernelServerPid()=>BetaPipeNative.ServerPid(pipe.SafePipeHandle);
            var expected=new BetaPipePeerExpectation(correlation.ServerPid,local.Expectation.SessionId,
                local.Expectation.AuthorizedNormalSid,BetaPipePeerRole.NormalManualRepair);
            if(KernelServerPid()!=expected.ExpectedPid) throw new UnauthorizedAccessException("Repair correlation does not match kernel server.");
            repair=expectedRepair is null?BetaPipeProcessProof.HoldKernelRepairPeer(pipe.SafePipeHandle,expected):
                BetaPipeProcessProof.HoldExpected(expectedRepair,expected);
            var connection=new BetaManualRepairPeer(pipe,local,repair,closure,journal,head,correlation);
            connection.VerifyLive();
            return connection;
        }
        catch { pipe?.Dispose(); repair?.Dispose(); closure?.Dispose(); local.Dispose(); throw; }
    }

    private uint KernelRepairPid()=>BetaPipeNative.ServerPid(_pipe.SafePipeHandle);
    private void VerifyLive()
    {
        if(_disposed || !_pipe.IsConnected || BetaJournalCommit.Read(_journal)!=_head ||
            !_elevated.Verify(()=>checked((uint)Environment.ProcessId)) || !_repair.Verify(KernelRepairPid))
            throw new UnauthorizedAccessException("Manual repair peer/head changed.");
        BetaPipeNative.VerifyHandle(_pipe.SafePipeHandle,_elevated.Expectation.AuthorizedNormalSid);
    }

    // Reject-only until actual owner-approved runas launch provenance, fixed
    // repair UI dispatch, health transfer and all-session Windows QA are
    // integrated. The head-bound frame is parsed to verify separation, but a
    // confirmed frame plus elevated token does NOT establish fresh UAC.
    internal async Task RejectUnactivatedRequestAsync(CancellationToken ct=default)
    {
        try
        {
            VerifyLive();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(15));
            byte[] frame=new byte[BetaRecoveryIntentCodec.FrameBytes];
            await _pipe.ReadExactlyAsync(frame,timeout.Token).ConfigureAwait(false);
            if(BetaRecoveryIntentCodec.Decode(frame,_challenge)!=BetaRecoveryFrame.ConfirmExactPrevious)
                throw new InvalidDataException("Unexpected recovery intent.");
            VerifyLive();
            await _pipe.WriteAsync(BetaRecoveryIntentCodec.Encode(_challenge,BetaRecoveryFrame.Rejected),timeout.Token).ConfigureAwait(false);
            await _pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
        }
        finally { Dispose(); }
    }
    // Typed result only after the actual same-owner protected repair peer
    // voluntarily exits. Never serialized and never accepted by update path.
    internal sealed class AcceptedRepairExit : IDisposable
    {
        private readonly SafeProcessHandle _exited;
        private readonly BetaPipePeerExpectation _owner;
        private BetaPipeProcessProof.NormalHealthToken? _health;
        private readonly BetaPipeProcessProof.NormalHealthToken _healthIdentity;
        private BetaManualRecoveryIntent.Consent? _consent;
        internal Guid TransactionId { get; }
        internal string OwnerSid=>_owner.AuthorizedNormalSid;
        internal uint SessionId=>_owner.SessionId;
        private AcceptedRepairExit(SafeProcessHandle exited,BetaPipePeerExpectation owner,
            BetaPipeProcessProof.NormalHealthToken health,BetaManualRecoveryIntent.Consent consent,Guid transactionId)
        { _exited=exited; _owner=owner; _health=_healthIdentity=health; _consent=consent; TransactionId=transactionId; }
        internal static AcceptedRepairExit FromAcceptedPeer(BetaManualRepairPeer peer,SafeProcessHandle exited,
            BetaPipeProcessProof.NormalHealthToken health,BetaManualRecoveryIntent.Consent consent)
        {
            if(peer._disposed || Interlocked.Exchange(ref peer._acceptedExitAvailable,0)!=1 ||
                !BetaPipeProcessProof.CompletedNormalExit(exited,peer._repair.Expectation.ExpectedPid) ||
                !health.MatchesProtectedOwner(peer._repair.Expectation.AuthorizedNormalSid,peer._repair.Expectation.SessionId))
                throw new UnauthorizedAccessException("Accepted repair peer unavailable.");
            return new(exited,peer._repair.Expectation,health,consent,peer._head.State.Transaction!.Id);
        }
        internal bool Verify()=>BetaPipeProcessProof.CompletedNormalExit(_exited,_owner.ExpectedPid);
        internal bool MatchesOwner(BetaPipeProcessProof.NormalHealthToken token)=>Verify() &&
            ReferenceEquals(token,_healthIdentity) && token.MatchesProtectedOwner(_owner.AuthorizedNormalSid,_owner.SessionId);
        internal BetaManualRecoveryIntent.Consent TakeConsent()
            => Verify()?Interlocked.Exchange(ref _consent,null)??throw new InvalidOperationException("Repair consent already taken."):
                throw new UnauthorizedAccessException("Repair exit unavailable.");
        internal BetaPipeProcessProof.NormalHealthToken TakeHealthToken()
            => Verify()?Interlocked.Exchange(ref _health,null)??throw new InvalidOperationException("Repair health token already taken."):
                throw new UnauthorizedAccessException("Repair exit unavailable.");
        public void Dispose(){Interlocked.Exchange(ref _consent,null);Interlocked.Exchange(ref _health,null)?.Dispose();_exited.Dispose();}
    }

    /// <summary>Fixed second elevated local confirmation. The trusted normal
    /// code must already have explicitly confirmed and launched this exact
    /// helper using runas, checking the actual returned handle. The elevated
    /// dialog supplies actual fresh user authorization even if OS elevation
    /// policy did not display a prompt. Not a claim that UAC showed a dialog.
    /// No positive branch can execute while activation gate is false.</summary>
    internal async Task<AcceptedRepairExit?> ConfirmAndObserveRepairExitAsync(CancellationToken ct=default)
    {
        if(!BetaManualRepairActivation.Enabled) { await RejectUnactivatedRequestAsync(ct).ConfigureAwait(false); return null; }
        BetaPipeProcessProof.NormalHealthToken? health=null; SafeProcessHandle? exited=null;
        try
        {
            VerifyLive();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMinutes(2));
            byte[] frame=new byte[BetaRecoveryIntentCodec.FrameBytes];
            await _pipe.ReadExactlyAsync(frame,timeout.Token).ConfigureAwait(false);
            if(BetaRecoveryIntentCodec.Decode(frame,_challenge)!=BetaRecoveryFrame.ConfirmExactPrevious)
                throw new InvalidDataException("Unexpected manual rescue intent.");
            VerifyLive();
            var tx=_head.State.Transaction??throw new UnauthorizedAccessException("Pending repair unavailable.");
            // Exact prior version is exclusively from the independently read
            // protected journal, not a received command or package.
            int answer=MessageBoxW(IntPtr.Zero,
                "Restore the previously authenticated Squadock version "+tx.Previous.Version+" for this pending update? The app will not be force-closed or restarted. This is a separate manual recovery authorization.",
                "Squadock administrator recovery confirmation",0x00000124);
            timeout.Token.ThrowIfCancellationRequested(); VerifyLive();
            if(answer!=6)
            {
                await _pipe.WriteAsync(BetaRecoveryIntentCodec.Encode(_challenge,BetaRecoveryFrame.Rejected),timeout.Token).ConfigureAwait(false);
                await _pipe.FlushAsync(timeout.Token).ConfigureAwait(false); return null;
            }
            // Two actual explicit dialogs and typed fixed runas path (normal
            // enrolled repair executable), same-user/session kernel peer proof.
            // This establishes explicit owner-authorized elevation, not whether
            // Windows policy actually showed its UAC consent prompt.
            var owner=new BetaRecoveryOwnerObservation(_repair.Expectation.AuthorizedNormalSid,_repair.Expectation.ExpectedPid,
                _repair.Expectation.SessionId,true,true,true,true,true);
            var intent=new BetaManualRecoveryIntent(_head);
            if(intent.Confirm(BetaRecoveryFrame.ConfirmExactPrevious,BetaJournalCommit.Read(_journal),owner)!=BetaRecoveryFrame.Accepted)
                throw new UnauthorizedAccessException("Manual recovery intent rejected.");
            health=_repair.CaptureRepairHealthToken(KernelRepairPid);
            VerifyLive();
            await _pipe.WriteAsync(BetaRecoveryIntentCodec.Encode(_challenge,BetaRecoveryFrame.Accepted),timeout.Token).ConfigureAwait(false);
            await _pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
            using var exitWindow=CancellationTokenSource.CreateLinkedTokenSource(timeout.Token); exitWindow.CancelAfter(TimeSpan.FromSeconds(30));
            await _pipe.ReadExactlyAsync(frame,exitWindow.Token).ConfigureAwait(false);
            // After writing receipt the normal repair may exit immediately:
            // verify local and journal, not a now-dead normal token. The same
            // held authenticated pipe and process cannot substitute peers.
            if(!_elevated.Verify(()=>checked((uint)Environment.ProcessId)) ||
                !intent.ReceiveFinalReceipt(BetaRecoveryIntentCodec.Decode(frame,_challenge),BetaJournalCommit.Read(_journal),owner,true))
                throw new UnauthorizedAccessException("Repair final receipt not verified.");
            bool clean=await _pipe.ReadAsync(new byte[1],exitWindow.Token).ConfigureAwait(false)==0;
            bool normalExit=clean&&await _repair.WaitForHeldRepairExitAsync(exitWindow.Token).ConfigureAwait(false);
            bool clear=normalExit && _elevated.Verify(()=>checked((uint)Environment.ProcessId)) &&
                !BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Running") &&
                !BetaTransactionMaintenance.Active(BetaTransactionMaintenance.MachineInstallerMarker) &&
                !BetaTransactionMaintenance.Active(BetaTransactionMaintenance.Marker) &&
                BetaAllSessionClientGuard.IsClear(checked((uint)Environment.ProcessId));
            var consent=intent.ObserveExit(BetaJournalCommit.Read(_journal),owner,clean,normalExit,clear);
            if(consent is null || !health.MatchesProtectedOwner(owner.OwnerSid,owner.SessionId)) return null;
            exited=_repair.DuplicateCompletedRepairExit();
            _acceptedExitAvailable=1;
            var result=AcceptedRepairExit.FromAcceptedPeer(this,exited,health,consent);
            exited=null;health=null;return result;
        }
        catch(Exception) { return null; }
        finally { exited?.Dispose();health?.Dispose();Dispose(); }
    }

    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern int MessageBoxW(IntPtr owner,string text,string title,uint flags);
    public void Dispose()
    { if(!_disposed){_disposed=true;_pipe.Dispose();_repair.Dispose();_elevated.Dispose();_closure.Dispose();} }
}
