// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Pipes;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>Separate UNWIRED recovery transport admission. Holds the exact
/// expected normal repair and elevated helper process objects, same owner and
/// session, independent enrolled closure, protected full pending journal head.
/// No IPC claim is accepted as UAC approval. No positive repair consent or
/// installer permit is minted by this admission class.</summary>
internal sealed class BetaManualRepairPeer : IDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly BetaPipeProcessProof _elevated,_repair;
    private readonly ProtectedHelperClosure _closure;
    private readonly ProtectedBetaJournalStore _journal;
    private readonly BetaJournalReadResult _head;
    private readonly byte[] _challenge;
    private bool _disposed;
    private BetaManualRepairPeer(NamedPipeClientStream pipe,BetaPipeProcessProof elevated,BetaPipeProcessProof repair,
        ProtectedHelperClosure closure,ProtectedBetaJournalStore journal,BetaJournalReadResult head,BetaPipeCorrelation correlation)
    {
        _pipe=pipe;_elevated=elevated;_repair=repair;_closure=closure;_journal=journal;_head=head;
        _challenge=BetaRecoveryIntentCodec.HeadBoundChallenge(correlation,head.HeadSha256);
    }
    // A real fixed runas launcher must supply the actual held normal repair
    // process object, not a received numeric PID. Dispatch remains disabled.
    internal static BetaManualRepairPeer ConnectElevated(BetaPipeCorrelation correlation,SafeProcessHandle expectedRepair,ProtectedBetaJournalStore journal)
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
            repair=BetaPipeProcessProof.HoldExpected(expectedRepair,new BetaPipePeerExpectation(correlation.ServerPid,
                local.Expectation.SessionId,local.Expectation.AuthorizedNormalSid,BetaPipePeerRole.NormalManualRepair));
            pipe=BetaPipeNative.ConnectClient(correlation,local.Expectation.AuthorizedNormalSid);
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
    public void Dispose()
    { if(!_disposed){_disposed=true;_pipe.Dispose();_repair.Dispose();_elevated.Dispose();_closure.Dispose();} }
}
