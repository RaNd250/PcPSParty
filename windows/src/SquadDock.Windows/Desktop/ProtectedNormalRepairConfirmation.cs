// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.InteropServices;
using System.IO.Pipes;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using Microsoft.Win32;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>Unwired normal repair UI boundary. Only exact enrolled helper
/// executable, normal interactive owner and ACL-verified owner anchor. No
/// damaged app image dependency; registration must still be protected and
/// point to the fixed app location. No key enrollment/launch/modification.</summary>
internal sealed class ProtectedNormalRepairConfirmation : IDisposable
{
    private readonly BetaPipeProcessProof _normal;
    private readonly ProtectedHelperClosure _closure;
    private readonly ProtectedBetaJournalAnchor _anchor;
    private readonly long _confirmed;
    private bool _disposed;
    private int _listenerCreated;
    internal BetaPipeCorrelation Correlation { get; }
    private ProtectedNormalRepairConfirmation(BetaPipeProcessProof normal,ProtectedHelperClosure closure,ProtectedBetaJournalAnchor anchor)
    {
        _normal=normal; _closure=closure; _anchor=anchor; _confirmed=System.Diagnostics.Stopwatch.GetTimestamp();
        Correlation=BetaPipeCorrelation.CreateManualRepair(normal.Expectation.ExpectedPid);
    }

    // Only future fixed normal repair dispatch with compiled trusted key may
    // invoke this. In current builds no production key/ready helper exists.
    // MessageBox is a real explicit user action, default No, not caller flags.
    internal static ProtectedNormalRepairConfirmation? ConfirmPending(ReadOnlySpan<byte> compiledSpki,CancellationToken ct=default)
    {
        BetaPipeProcessProof? normal=null; ProtectedHelperClosure? closure=null;
        try
        {
            if(!BetaManualRepairActivation.Enabled || BetaUpdateBootstrapPolicy.Evaluate(compiledSpki,false,false)!=BetaUpdateBootstrapState.ProtectedHelperUnavailable) return null;
            normal=BetaPipeProcessProof.HoldCurrent(BetaPipePeerRole.NormalManualRepair);
            var anchor=ReadAnchor(normal.Expectation.AuthorizedNormalSid);
            if(!anchor.HasPendingTransaction ||
                !CryptographicOperations.FixedTimeEquals(SHA256.HashData(compiledSpki),Convert.FromHexString(anchor.PinnedKeySha256))) return null;
            closure=ProtectedHelperClosure.Probe(anchor.HelperClosureSha256,anchor.HelperProtocol,ct);
            if(!closure.Identity.ExecutionEnabledClaim) return null;
            ct.ThrowIfCancellationRequested();
            // The normal owner may read only anchor summary, not protected
            // transaction contents. Explain exact scope, not unverified version.
            int answer=MessageBoxW(IntPtr.Zero,
                "Squadock has a protected pending update. Restore only the previously authenticated installed version for that pending transaction? Close any active Squadock sessions before continuing. Windows may request administrator approval. No other version or package will be selected.",
                "Squadock manual recovery",0x00000124 /* MB_YESNO | MB_ICONQUESTION | MB_DEFBUTTON2 */);
            ct.ThrowIfCancellationRequested();
            if(answer!=6 || !normal.Verify(()=>checked((uint)Environment.ProcessId)) || ReadAnchor(anchor.AuthorizedUserSid)!=anchor) return null;
            var result=new ProtectedNormalRepairConfirmation(normal,closure,anchor);
            normal=null; closure=null; return result;
        }
        catch(Exception) { return null; }
        finally { closure?.Dispose(); normal?.Dispose(); }
    }

    internal byte[] VerifiedFrameChallenge()
    {
        if(_disposed || System.Diagnostics.Stopwatch.GetElapsedTime(_confirmed)>TimeSpan.FromMinutes(2) ||
            !_normal.Verify(()=>checked((uint)Environment.ProcessId)) || ReadAnchor(_anchor.AuthorizedUserSid)!=_anchor)
            throw new UnauthorizedAccessException("Manual owner confirmation expired or protected anchor changed.");
        return BetaRecoveryIntentCodec.HeadBoundChallenge(Correlation,_anchor.HeadSha256);
    }

    // Actual fixed launch route, hard-gated until independent interactive
    // Windows repair/UAC QA and enrolled trust bootstrap. No caller executable,
    // shell arguments, version, path or credentials are accepted.
    internal async Task<bool> LaunchConfirmedRepairAsync(CancellationToken ct=default)
    {
        if(!BetaManualRepairActivation.Enabled) return false;
        using var listener=CreateRejectOnlyListener();
        string root=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify);
        string directory=Path.Combine(root,"Squadock-Beta-Helper");
        string path=Path.Combine(directory,"Squadock.UpdateHelper.exe");
        if(!Path.IsPathFullyQualified(path)) return false;
        _=VerifiedFrameChallenge(); ct.ThrowIfCancellationRequested();
        // Name has a validated fixed alphabet, no whitespace or shell syntax.
        // ShellExecute runas returns the actual launched helper process handle.
        var start=new System.Diagnostics.ProcessStartInfo(path)
        {
            UseShellExecute=true,Verb="runas",WorkingDirectory=directory,
            Arguments="--manual-repair-elevated "+Correlation.Name
        };
        try
        {
            using var helper=System.Diagnostics.Process.Start(start)??throw new InvalidOperationException("Repair elevation did not return a process.");
            _=VerifiedFrameChallenge();
            return await listener.ConfirmAndRequestExitAsync(helper.SafeHandle,ct).ConfigureAwait(false);
        }
        catch(Exception) { return false; }
    }

    // A listener can only be created from the actual dialog-confirmed
    // normal repair object. No path, transaction or version is accepted.
    // The launcher/positive route remains disabled in this milestone.
    private RepairListener CreateRejectOnlyListener()
    {
        _=VerifiedFrameChallenge();
        if(Interlocked.Exchange(ref _listenerCreated,1)!=0) throw new InvalidOperationException("Repair confirmation already used.");
        return new RepairListener(this,BetaPipeNative.CreateServer(Correlation,_anchor.AuthorizedUserSid));
    }

    internal sealed class RepairListener : IDisposable
    {
        private readonly ProtectedNormalRepairConfirmation _owner;
        private readonly NamedPipeServerStream _server;
        private int _used;
        internal RepairListener(ProtectedNormalRepairConfirmation owner,NamedPipeServerStream server)
        { _owner=owner; _server=server; }
        // Fixed runas launcher supplies the actual returned process handle.
        // A true result is only exit permission for this normal repair UI,
        // never recovery consent or a health token.
        internal async Task<bool> ConfirmAndRequestExitAsync(SafeProcessHandle actualLaunchedHelper,CancellationToken ct=default)
        {
            if(Interlocked.Exchange(ref _used,1)!=0) throw new InvalidOperationException("Repair listener already used.");
            var expectation=new BetaPipePeerExpectation(BetaPipeProcessProof.PidOf(actualLaunchedHelper),
                _owner._normal.Expectation.SessionId,_owner._anchor.AuthorizedUserSid,BetaPipePeerRole.ElevatedInteractiveAdministrator);
            using var helper=BetaPipeProcessProof.HoldExpected(actualLaunchedHelper,expectation);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                await _server.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
                void Verify()
                {
                    _=_owner.VerifiedFrameChallenge();
                    BetaPipeNative.VerifyHandle(_server.SafePipeHandle,_owner._anchor.AuthorizedUserSid);
                    if(!helper.Verify(()=>BetaPipeNative.ClientPid(_server.SafePipeHandle))) throw new UnauthorizedAccessException("Repair helper identity changed.");
                }
                Verify(); byte[] challenge=_owner.VerifiedFrameChallenge();
                await _server.WriteAsync(BetaRecoveryIntentCodec.Encode(challenge,BetaRecoveryFrame.ConfirmExactPrevious),timeout.Token).ConfigureAwait(false);
                await _server.FlushAsync(timeout.Token).ConfigureAwait(false);
                byte[] response=new byte[BetaRecoveryIntentCodec.FrameBytes];
                await _server.ReadExactlyAsync(response,timeout.Token).ConfigureAwait(false);
                var reply=BetaRecoveryIntentCodec.Decode(response,challenge);
                if(reply==BetaRecoveryFrame.Rejected)
                {
                    if(await _server.ReadAsync(new byte[1],timeout.Token).ConfigureAwait(false)!=0)
                        throw new InvalidDataException("Unexpected bytes after repair rejection.");
                    return false;
                }
                if(reply!=BetaRecoveryFrame.Accepted || !BetaManualRepairActivation.Enabled)
                    throw new InvalidDataException("Unexpected repair response, activation unavailable.");
                Verify();
                // Final receipt means the actual normal repair process read
                // the elevated acceptance. Its fixed dispatch must exit
                // normally after closing this pipe. No forced process close.
                await _server.WriteAsync(BetaRecoveryIntentCodec.Encode(challenge,BetaRecoveryFrame.FinalReceipt),timeout.Token).ConfigureAwait(false);
                await _server.FlushAsync(timeout.Token).ConfigureAwait(false);
                return true;
            }
            finally{Dispose();}
        }
        public void Dispose()=>_server.Dispose();
    }

    internal static ProtectedBetaJournalAnchor ReadAnchor(string ownerSid)
    {
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var software=machine.OpenSubKey("SOFTWARE",writable:false)??throw new UnauthorizedAccessException();
        using var key=machine.OpenSubKey(ProtectedBetaJournalStore.RegistryPath,writable:false)??throw new UnauthorizedAccessException();
        if(ProtectedBetaJournalStore.VerifyRegistry(software,key)!=ownerSid) throw new UnauthorizedAccessException("Recovery owner anchor unavailable.");
        byte[] bytes=ProtectedBetaJournalStore.ReadAnchorBytes(key.Handle);
        var anchor=ProtectedBetaJournalAnchor.Decode(bytes); anchor.MatchReader(ownerSid);
        if(ProtectedBetaJournalStore.VerifyRegistry(software,key)!=ownerSid || !bytes.AsSpan().SequenceEqual(ProtectedBetaJournalStore.ReadAnchorBytes(key.Handle)))
            throw new UnauthorizedAccessException("Recovery anchor changed.");
        return anchor;
    }
    public void Dispose(){if(!_disposed){_disposed=true;_closure.Dispose();_normal.Dispose();}}
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern int MessageBoxW(IntPtr owner,string text,string title,uint flags);
}
