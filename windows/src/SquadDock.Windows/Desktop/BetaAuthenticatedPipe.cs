// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Pipes;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>UNWIRED one-shot beta update connection. No process launch, UAC,
/// installer invocation, registry change, or release key supplied by IPC.
/// Independent protected staging/manifest verification is mandatory after read.</summary>
internal sealed class BetaAuthenticatedPipe : IDisposable
{
    private readonly PipeStream _pipe;
    private readonly BetaPipeProcessProof _local, _peer;
    private readonly BetaPipeCorrelation _correlation;
    private readonly bool _normalServer;
    private int _used;
    private bool _disposed;
    private Stream? _payload;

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

    internal async Task<BetaPipeAcknowledgement> TransferOnceAsync(BetaReleaseIdentity expected,ReadOnlyMemory<byte> manifest,
        ReadOnlyMemory<byte> signature,Stream installer,CancellationToken ct=default)
    {
        if(!_normalServer || Interlocked.CompareExchange(ref _used,1,0)!=0) throw new InvalidOperationException("Beta pipe transfer is single-use.");
        try
        {
            VerifyConnection();
            byte[] challenge=_correlation.ChallengeCopy();
            await BetaUpdateTransfer.WriteAsync(_pipe,challenge,expected,manifest,signature,installer,ct).ConfigureAwait(false);
            // The helper may spend time rehashing protected staged bytes. Bound
            // reply wait by the codec timeout; no retry on ambiguous failure.
            var result=await BetaPipeResponse.ReadAsync(_pipe,challenge,ct).ConfigureAwait(false);
            VerifyConnection();
            return result;
        }
        finally { Dispose(); }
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

    internal async Task RespondOnceAsync(BetaPipeAcknowledgement result,CancellationToken ct=default)
    {
        if(_normalServer || Interlocked.CompareExchange(ref _used,2,1)!=1 || _payload is null) throw new InvalidOperationException("Beta pipe response is single-use.");
        try
        {
            // The verified staging caller must have fully consumed the single
            // bounded frame and correlated trailer before acknowledging it.
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(15));
            if(await _payload.ReadAsync(new byte[1],timeout.Token).ConfigureAwait(false)!=0) throw new InvalidDataException("Beta transfer was not fully consumed.");
            VerifyConnection();
            // VerifiedStaging acknowledges only verified data, never execution.
            await BetaPipeResponse.WriteAsync(_pipe,_correlation.ChallengeCopy(),result,timeout.Token).ConfigureAwait(false);
            // Keep the authenticated helper alive/connected until the normal
            // sender closes after reading the response. No third command is
            // interpreted; any extra byte is rejected. A short timeout closes
            // the one-shot channel without retrying or claiming installation.
            if(await _pipe.ReadAsync(new byte[1],timeout.Token).ConfigureAwait(false)!=0) throw new InvalidDataException("Unexpected data after beta response.");
        }
        finally { Dispose(); }
    }
    public void Dispose()
    {
        if(_disposed) return; _disposed=true;
        _payload?.Dispose(); _pipe.Dispose(); _peer.Dispose(); _local.Dispose();
    }
}
