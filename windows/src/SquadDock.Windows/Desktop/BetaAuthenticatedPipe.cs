// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Pipes;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>UNWIRED one-shot beta update connection. No process launch, UAC,
/// installer invocation, registry change, or release key supplied by IPC.
/// Independent protected staging/manifest verification is mandatory after read.</summary>
internal sealed class BetaAuthenticatedPipe : IDisposable, IBetaProtectedHandoffLease
{
    private readonly PipeStream _pipe;
    private readonly BetaPipeProcessProof _local, _peer;
    private readonly BetaPipeCorrelation _correlation;
    private readonly bool _normalServer;
    private int _used;
    private bool _disposed;
    private Stream? _payload;
    private readonly SemaphoreSlim _control = new(1,1);
    private byte _sequence;
    private BetaLeasePhase _normalPhase=BetaLeasePhase.ProtectedReady;
    private bool _helperStageReady;
    private bool _acceptedExitEvidenceAvailable;
    public BetaHelperOutcome Outcome { get; private set; }=BetaHelperOutcome.Unconfirmed;

    // Non-serializable capability minted only after authenticated intent,
    // final receipt, normal held-process exit, and independent post-exit check.
    internal sealed class AcceptedVoluntaryExit : IDisposable
    {
        private readonly SafeProcessHandle _exited;
        private readonly uint _pid;
        private BetaPipeProcessProof.NormalHealthToken? _health;
        private readonly BetaPipeProcessProof.NormalHealthToken? _healthIdentity;
        private readonly BetaPipePeerExpectation _owner;
        private AcceptedVoluntaryExit(SafeProcessHandle exited,BetaPipePeerExpectation owner,BetaPipeProcessProof.NormalHealthToken? health)
        { _exited=exited; _pid=owner.ExpectedPid; _owner=owner; _health=health; _healthIdentity=health; }
        internal bool Verify()=>BetaPipeProcessProof.CompletedNormalExit(_exited,_pid);
        internal bool MatchesOwner(BetaPipeProcessProof.NormalHealthToken token)=>
            Verify() && ReferenceEquals(token,_healthIdentity) && token.MatchesProtectedOwner(_owner.AuthorizedNormalSid,_owner.SessionId);
        internal BetaPipeProcessProof.NormalHealthToken TakeNormalHealthToken()
        {
            if(!Verify())throw new UnauthorizedAccessException("Accepted exit no longer verified.");
            return Interlocked.Exchange(ref _health,null)??throw new InvalidOperationException("Normal health token unavailable or already consumed.");
        }
        internal static AcceptedVoluntaryExit FromAcceptedPipe(BetaAuthenticatedPipe pipe,BetaPipeProcessProof.NormalHealthToken? health)
        {
            if(pipe._normalServer || pipe._disposed || !pipe._acceptedExitEvidenceAvailable)
                throw new UnauthorizedAccessException("Authenticated voluntary exit not observed.");
            pipe._acceptedExitEvidenceAvailable=false;
            if(health is not null && !health.MatchesProtectedOwner(pipe._peer.Expectation.AuthorizedNormalSid,pipe._peer.Expectation.SessionId))
                throw new UnauthorizedAccessException("Normal health owner changed.");
            return new(pipe._peer.DuplicateCompletedNormalExit(),pipe._peer.Expectation,health);
        }
        public void Dispose(){Interlocked.Exchange(ref _health,null)?.Dispose();_exited.Dispose();}
    }

    private BetaAuthenticatedPipe(PipeStream pipe,BetaPipeProcessProof local,BetaPipeProcessProof peer,BetaPipeCorrelation correlation,bool normalServer)
    { _pipe=pipe; _local=local; _peer=peer; _correlation=correlation; _normalServer=normalServer; VerifyConnection(); }

    internal sealed class Listener : IDisposable
    {
        private NamedPipeServerStream? _server;
        private BetaPipeProcessProof? _local;
        private bool _used;
        internal BetaPipeCorrelation Correlation { get; }
        internal Listener()
        {
            _local=BetaPipeProcessProof.HoldCurrent(BetaPipePeerRole.NormalInteractiveUser);
            try
            {
                Correlation=BetaPipeCorrelation.Create(_local.Expectation.ExpectedPid);
                _server=BetaPipeNative.CreateServer(Correlation,_local.Expectation.AuthorizedNormalSid);
            }
            catch { Dispose(); throw; }
        }
        internal async Task<BetaAuthenticatedPipe> AcceptOnceAsync(SafeProcessHandle actualLaunchedHelper,CancellationToken ct=default)
        {
            if(_used || _server is null || _local is null) throw new InvalidOperationException("Beta pipe listener can accept only once.");
            _used=true;
            BetaPipeProcessProof? helper=null;
            try
            {
                // Actual expected process handle, returned by future authorized
                // launch, not a PID obtained from the pipe or release metadata.
                var expected=new BetaPipePeerExpectation(BetaPipeProcessProof.PidOf(actualLaunchedHelper),_local.Expectation.SessionId,
                    _local.Expectation.AuthorizedNormalSid,BetaPipePeerRole.ElevatedInteractiveAdministrator);
                helper=BetaPipeProcessProof.HoldExpected(actualLaunchedHelper,expected);
                using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct); lifetime.CancelAfter(TimeSpan.FromMinutes(2));
                await _server.WaitForConnectionAsync(lifetime.Token).ConfigureAwait(false);
                var authenticated=new BetaAuthenticatedPipe(_server,_local,helper,Correlation,normalServer:true);
                _server=null; _local=null; helper=null; // ownership transferred
                return authenticated;
            }
            catch { helper?.Dispose(); Dispose(); throw; }
        }
        public void Dispose() { _server?.Dispose(); _server=null; _local?.Dispose(); _local=null; }
    }

    internal static BetaAuthenticatedPipe ConnectElevated(BetaPipeCorrelation correlation,SafeProcessHandle expectedNormalProcess)
    {
        if(correlation.IsManualRepair||correlation.IsConsent||correlation.IsEnrollment) throw new UnauthorizedAccessException("Manual repair cannot enter update protocol.");
        var local=BetaPipeProcessProof.HoldCurrent(BetaPipePeerRole.ElevatedInteractiveAdministrator);
        BetaPipeProcessProof? peer=null; NamedPipeClientStream? pipe=null;
        try
        {
            // Future bootstrap must validate and retain the parent process handle
            // before connection. Name/challenge cannot authenticate the server.
            var expected=new BetaPipePeerExpectation(correlation.ServerPid,local.Expectation.SessionId,
                local.Expectation.AuthorizedNormalSid,BetaPipePeerRole.NormalInteractiveUser);
            peer=BetaPipeProcessProof.HoldExpected(expectedNormalProcess,expected);
            pipe=BetaPipeNative.ConnectClient(correlation,local.Expectation.AuthorizedNormalSid);
            return new BetaAuthenticatedPipe(pipe,local,peer,correlation,normalServer:false);
        }
        catch { pipe?.Dispose(); peer?.Dispose(); local.Dispose(); throw; }
    }

    // Elevated rendezvous: pipe ACL and actual kernel endpoint first.
    // Never open the command-line numeric PID on its own. A live process
    // object remains pinned from this moment through the accepted exit.
    internal static BetaAuthenticatedPipe ConnectElevatedFromKernelPeer(BetaPipeCorrelation correlation)
    {
        var local=BetaPipeProcessProof.HoldCurrent(BetaPipePeerRole.ElevatedInteractiveAdministrator);
        BetaPipeProcessProof? peer=null;NamedPipeClientStream? pipe=null;
        try
        {
            pipe=BetaPipeNative.ConnectClient(correlation,local.Expectation.AuthorizedNormalSid);
            uint kernelPid=BetaPipeNative.ServerPid(pipe.SafePipeHandle);
            if(kernelPid==0||kernelPid!=correlation.ServerPid)throw new UnauthorizedAccessException("Kernel beta pipe server identity differs.");
            var expected=new BetaPipePeerExpectation(kernelPid,local.Expectation.SessionId,
                local.Expectation.AuthorizedNormalSid,BetaPipePeerRole.NormalInteractiveUser);
            peer=BetaPipeProcessProof.HoldKernelNormalPeer(pipe.SafePipeHandle,expected);
            var connection=new BetaAuthenticatedPipe(pipe,local,peer,correlation,normalServer:false);
            pipe=null;peer=null;
            return connection;
        }
        catch{pipe?.Dispose();peer?.Dispose();local.Dispose();throw;}
    }

    private void VerifyConnection()
    {
        ObjectDisposedException.ThrowIf(_disposed,this);
        if(!_pipe.IsConnected) throw new UnauthorizedAccessException("Local beta pipe not connected.");
        var handle=_pipe.SafePipeHandle;
        BetaPipeNative.VerifyHandle(handle,_local.Expectation.AuthorizedNormalSid);
        Func<uint> peerPid=_normalServer?()=>BetaPipeNative.ClientPid(handle):()=>BetaPipeNative.ServerPid(handle);
        // Peer PID comes from the kernel pipe endpoint on the correct side.
        // Our own held process is checked against the actual current PID.
        if(!_local.Verify(()=>checked((uint)Environment.ProcessId)) || !_peer.Verify(peerPid)) throw new UnauthorizedAccessException("Local beta pipe peer identity not verified.");
    }

    /// <summary>Transfer one candidate. A verified-stage acknowledgement keeps
    /// the authenticated connection open as a revocable handoff lease.</summary>
    internal async Task<IBetaProtectedHandoffLease> TransferOnceAsync(BetaReleaseIdentity expected,ReadOnlyMemory<byte> manifest,
        ReadOnlyMemory<byte> signature,Stream installer,CancellationToken ct=default)
    {
        if(!_normalServer || Interlocked.CompareExchange(ref _used,1,0)!=0) throw new InvalidOperationException("Beta pipe transfer is single-use.");
        try
        {
            VerifyConnection();
            byte[] challenge=_correlation.ChallengeCopy();
            await BetaUpdateTransfer.WriteAsync(_pipe,challenge,expected,manifest,signature,installer,ct).ConfigureAwait(false);
            var result=await BetaPipeResponse.ReadAsync(_pipe,challenge,ct).ConfigureAwait(false);
            VerifyConnection();
            Outcome=result==BetaPipeAcknowledgement.VerifiedStaging?BetaHelperOutcome.ProtectedReady:BetaHelperOutcome.Rejected;
            if(Outcome!=BetaHelperOutcome.ProtectedReady) Dispose();
            return this;
        }
        catch { Dispose(); throw; }
    }

    public Task<bool> ConfirmWaitForVoluntaryExitAsync(CancellationToken ct) => ExchangeControlAsync(BetaLeaseCommand.WaitForVoluntaryExit,ct);
    public Task<bool> CommitExitIntentAsync(CancellationToken ct) => ExchangeControlAsync(BetaLeaseCommand.CommitExitIntent,ct);
    public async Task AbortAsync(CancellationToken ct)
    {
        if(_disposed || Outcome!=BetaHelperOutcome.ProtectedReady) return;
        try { _=await ExchangeControlAsync(BetaLeaseCommand.Abort,ct).ConfigureAwait(false); }
        finally { Dispose(); }
    }

    private async Task<bool> ExchangeControlAsync(BetaLeaseCommand command,CancellationToken ct)
    {
        if(!_normalServer || _disposed || Outcome!=BetaHelperOutcome.ProtectedReady) return false;
        if(!await _control.WaitAsync(0,ct).ConfigureAwait(false)) { Dispose(); return false; }
        try
        {
            bool allowed=command switch
            {
                BetaLeaseCommand.WaitForVoluntaryExit=>_normalPhase==BetaLeasePhase.ProtectedReady,
                BetaLeaseCommand.CommitExitIntent=>_normalPhase==BetaLeasePhase.WaitAccepted,
                BetaLeaseCommand.Abort=>_normalPhase is BetaLeasePhase.ProtectedReady or BetaLeasePhase.WaitAccepted or BetaLeasePhase.ExitIntentAccepted or BetaLeasePhase.ExitIntentConfirmed,
                _=>false
            };
            if(!allowed) { Dispose(); return false; }
            VerifyConnection(); byte[] challenge=_correlation.ChallengeCopy();
            var request=new BetaLeaseRequest(++_sequence,command);
            await BetaPipeLeaseControl.WriteRequestAsync(_pipe,challenge,request,ct).ConfigureAwait(false);
            var response=await BetaPipeLeaseControl.ReadResponseAsync(_pipe,challenge,request,ct).ConfigureAwait(false);
            if(response.Reply==BetaLeaseReply.Rejected) { _normalPhase=BetaLeasePhase.Rejected; Dispose(); return false; }
            if(command==BetaLeaseCommand.Abort)
            {
                _normalPhase=BetaLeasePhase.Aborted; Dispose(); return response.Reply==BetaLeaseReply.Aborted;
            }
            VerifyConnection();
            if(command==BetaLeaseCommand.WaitForVoluntaryExit) { _normalPhase=BetaLeasePhase.WaitAccepted; return true; }
            _normalPhase=BetaLeasePhase.ExitIntentAccepted;
            // A final one-way receipt proves the normal peer actually read the
            // correlated positive acceptance. No extra response/retry loop.
            var receipt=new BetaLeaseRequest(++_sequence,BetaLeaseCommand.ConfirmExitIntentReceipt);
            await BetaPipeLeaseControl.WriteRequestAsync(_pipe,challenge,receipt,ct).ConfigureAwait(false);
            _normalPhase=BetaLeasePhase.ExitIntentConfirmed;
            return true;
        }
        catch { Dispose(); throw; }
        finally { _control.Release(); }
    }

    internal async Task<BetaTransferInput> ReadOnceAsync(CancellationToken ct=default)
    {
        if(_normalServer || Interlocked.CompareExchange(ref _used,1,0)!=0) throw new InvalidOperationException("Beta pipe request is single-use.");
        try
        {
            VerifyConnection();
            var input=await BetaUpdateTransfer.ReadHeaderAsync(_pipe,_correlation.ChallengeCopy(),ct).ConfigureAwait(false);
            _payload=input.Payload;
            return input;
        }
        catch { Dispose(); throw; }
    }

    /// <summary>Trusted helper only: complete frame/trailer consumption and an
    /// independently reverified protected copy, signed bytes, expected closure
    /// and current protected state precede a positive acknowledgement. No
    /// durable Stage/serial burn yet while the normal process is running.</summary>
    internal async Task RespondOnceAsync(BetaPipeAcknowledgement result,Func<CancellationToken,Task<bool>> reverifyProtectedReady,CancellationToken ct=default)
    {
        if(_normalServer || Interlocked.CompareExchange(ref _used,2,1)!=1 || _payload is null) throw new InvalidOperationException("Beta pipe response is single-use.");
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(15));
            if(await _payload.ReadAsync(new byte[1],timeout.Token).ConfigureAwait(false)!=0) throw new InvalidDataException("Beta transfer was not fully consumed.");
            VerifyConnection();
            if(result==BetaPipeAcknowledgement.VerifiedStaging && !await reverifyProtectedReady(timeout.Token).ConfigureAwait(false)) result=BetaPipeAcknowledgement.Rejected;
            VerifyConnection();
            await BetaPipeResponse.WriteAsync(_pipe,_correlation.ChallengeCopy(),result,timeout.Token).ConfigureAwait(false);
            _helperStageReady=result==BetaPipeAcknowledgement.VerifiedStaging;
            if(!_helperStageReady)
            {
                // Rejected transfer is terminal. Await sender closure without
                // interpreting any extra data as a request.
                if(await _pipe.ReadAsync(new byte[1],timeout.Token).ConfigureAwait(false)!=0) throw new InvalidDataException("Unexpected data after rejection.");
                Dispose();
            }
        }
        catch { Dispose(); throw; }
    }

    /// <summary>Trusted helper: evaluate separate wait, final intent and receipt
    /// only after each independent local protected state/closure check. Revocation
    /// or ambiguity aborts and drops the stage through the caller's ownership.
    /// A positive return proves observed exit and post-exit recheck only; the
    /// journal still must durably Stage/burn serial and all installation gates
    /// must be reverified before any installer side effect.</summary>
    internal async Task<BetaLeasePhase> WaitForLeaseControlsAsync(
        Func<BetaLeaseCommand,CancellationToken,Task<bool>> reverifyProtectedBeforeAcceptance,
        Func<CancellationToken,Task<bool>> independentlyReverifyAllClientsStoppedAfterExit,
        CancellationToken ct=default,
        Action<AcceptedVoluntaryExit>? acceptExitEvidence=null,bool captureNormalHealth=false)
    {
        if(captureNormalHealth&&acceptExitEvidence is null)throw new ArgumentException("Normal health capability requires an accepted exit owner.");
        if(_normalServer || !_helperStageReady || Interlocked.CompareExchange(ref _used,3,2)!=2)
            throw new InvalidOperationException("Beta pipe lease is unavailable or already consumed.");
        var state=new BetaLeaseControlState(); bool finalReplyDelivered=false;
        byte[] challenge=_correlation.ChallengeCopy();
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct); lifetime.CancelAfter(TimeSpan.FromMinutes(2));
        CancellationTokenSource? exitWindow=null;
        BetaPipeProcessProof.NormalHealthToken? capturedHealth=null;
        try
        {
            VerifyConnection();
            while(!state.Terminal)
            {
                CancellationToken token=exitWindow?.Token??lifetime.Token;
                var request=await BetaPipeLeaseControl.ReadRequestOrEofAsync(_pipe,challenge,token).ConfigureAwait(false);
                if(request is null)
                {
                    // A clean EOF before final acceptance + explicit receipt is
                    // ALWAYS abort, even if the normal process already exited.
                    if(state.Phase!=BetaLeasePhase.ExitIntentConfirmed || !finalReplyDelivered) { state.Abort(); break; }
                    bool exited=await _peer.WaitForHeldNormalExitAsync(token).ConfigureAwait(false);
                    bool ready=exited && _local.Verify(()=>checked((uint)Environment.ProcessId)) &&
                        await independentlyReverifyAllClientsStoppedAfterExit(token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    _=state.ObserveExit(finalReplyDelivered,true,exited,ready);
                    break;
                }
                var control=request.Value;
                if(control.Command==BetaLeaseCommand.ConfirmExitIntentReceipt)
                {
                    // After the helper's authenticated final reply was sent the
                    // normal process may exit immediately after writing receipt.
                    // The same held one-shot pipe cannot reconnect. Reverify local
                    // helper and protected state, not the now-exiting normal token.
                    bool ready=state.CanAccept(control) && finalReplyDelivered &&
                        _local.Verify(()=>checked((uint)Environment.ProcessId)) &&
                        await reverifyProtectedBeforeAcceptance(control.Command,token).ConfigureAwait(false);
                    if(!state.ConfirmReceipt(control,ready)) break; // no reply/retry to receipt
                    continue;
                }
                if(control.Command==BetaLeaseCommand.Abort)
                {
                    // Valid correlated revocation is terminal even if the normal
                    // peer disappears before the acknowledgement is delivered.
                    var aborted=state.Apply(control,false);
                    await BetaPipeLeaseControl.WriteResponseAsync(_pipe,challenge,aborted,token).ConfigureAwait(false);
                    break;
                }
                VerifyConnection();
                bool independentlyReady=state.CanAccept(control) && await reverifyProtectedBeforeAcceptance(control.Command,token).ConfigureAwait(false);
                VerifyConnection();
                var response=state.Apply(control,independentlyReady);
                if(captureNormalHealth&&response.Reply==BetaLeaseReply.ExitIntentAccepted)
                {
                    if(capturedHealth is not null)throw new InvalidOperationException("Duplicate normal health capability.");
                    VerifyConnection();
                    capturedHealth=_peer.CaptureNormalHealthToken(()=>BetaPipeNative.ServerPid(_pipe.SafePipeHandle));
                    VerifyConnection();
                }
                await BetaPipeLeaseControl.WriteResponseAsync(_pipe,challenge,response,token).ConfigureAwait(false);
                if(response.Reply==BetaLeaseReply.ExitIntentAccepted)
                {
                    finalReplyDelivered=true;
                    exitWindow=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); exitWindow.CancelAfter(TimeSpan.FromSeconds(30));
                }
            }
            if(state.Phase==BetaLeasePhase.ExitObservedAndReverified && acceptExitEvidence is not null)
            {
                _acceptedExitEvidenceAvailable=true;
                if(captureNormalHealth&&capturedHealth is null)throw new UnauthorizedAccessException("No captured normal health capability.");
                var evidence=AcceptedVoluntaryExit.FromAcceptedPipe(this,capturedHealth);
                try
                {
                    acceptExitEvidence(evidence);
                    capturedHealth=null; // transfer only on successful callback
                }
                catch { evidence.Dispose(); throw; }
            }
            return state.Phase;
        }
        catch(Exception) { state.Abort(); return BetaLeasePhase.Aborted; }
        finally { capturedHealth?.Dispose(); exitWindow?.Dispose(); Dispose(); }
    }
    public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    public void Dispose()
    {
        if(_disposed) return; _disposed=true;
        _payload?.Dispose(); _pipe.Dispose(); _peer.Dispose(); _local.Dispose();
    }
}
