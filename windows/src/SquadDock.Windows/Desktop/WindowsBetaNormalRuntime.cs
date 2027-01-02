// SPDX-License-Identifier: AGPL-3.0-or-later
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

internal static partial class BetaAllSessionClientGuard
{
    // Normal discovery excludes only the independently held current normal client
    // and, after approved ShellExecute, its own exact held elevated helper. No
    // arbitrary PID, no weakening of the privileged all-client exclusion.
    internal static bool IsClearWithCurrentNormalClient(BetaPipeProcessProof current,BetaPipeProcessProof? expectedHelper)
    {
        uint self=checked((uint)Environment.ProcessId);uint? helper=expectedHelper?.Expectation.ExpectedPid;
        bool valid()=>current.Expectation.Role==BetaPipePeerRole.NormalInteractiveUser&&current.Expectation.ExpectedPid==self&&current.Verify(()=>self)&&
            (expectedHelper is null||expectedHelper.Expectation.Role==BetaPipePeerRole.ElevatedInteractiveAdministrator&&expectedHelper.Expectation.AuthorizedNormalSid==current.Expectation.AuthorizedNormalSid&&expectedHelper.Expectation.SessionId==current.Expectation.SessionId&&expectedHelper.Verify(()=>helper!.Value));
        return valid()&&IsClearCore(helper,self)&&valid();
    }
}

/// <summary>Concrete normal-only discovery/temporary candidate/UAC pipe handoff.
/// No startup wiring, production key or automatic exit. Actual GUI must provide
/// affirmative live idle/consent observations; missing observations block.
/// Protected helper entrypoint is independently disabled in this draft.</summary>
internal sealed class WindowsBetaNormalRuntime : IAsyncDisposable
{
    private readonly byte[] _pin;
    private readonly ProtectedBetaDiscoverySnapshot _enrollment;
    private readonly BetaPipeProcessProof _normal;
    private readonly SignedBetaReleaseClient _client;
    private readonly Func<BetaUpdateRunSnapshot> _ui;
    private readonly object _gate=new();
    private BetaPipeProcessProof? _expectedHelper;
    private bool _disposed;
    internal BetaUpdateCoordinator Coordinator { get; }
    private WindowsBetaNormalRuntime(byte[] pin,ProtectedBetaDiscoverySnapshot enrollment,BetaPipeProcessProof normal,Func<BetaUpdateRunSnapshot> ui)
    {
        _pin=pin;_enrollment=enrollment;_normal=normal;_ui=ui;
        _client=new SignedBetaReleaseClient(pin,enrollment.State.HelperIdentity);
        Coordinator=new BetaUpdateCoordinator(Observe,ReadProtectedState,()=>new PrivateCandidate(),_client.DiscoverAndStageAsync,RequestProtectedHandoffAsync);
    }
    internal static WindowsBetaNormalRuntime? TryCreate(ReadOnlyMemory<byte> independentlyCompiledSpki,Func<BetaUpdateRunSnapshot> ui)
    {
        // Missing key or user opt-out never causes network traffic or UAC.
        if(independentlyCompiledSpki.Length is <1 or >2048||!ui().UserOptedIn)return null;
        byte[] pin=independentlyCompiledSpki.ToArray();var enrollment=ProtectedBetaDiscoveryReader.TryRead(pin);
        if(enrollment is null||!enrollment.State.BetaUpdatesOptedIn)return null;
        BetaPipeProcessProof? normal=null;
        try{normal=BetaPipeProcessProof.HoldCurrent(BetaPipePeerRole.NormalInteractiveUser);var runtime=new WindowsBetaNormalRuntime(pin,enrollment,normal,ui);normal=null;return runtime;}
        catch(Exception){normal?.Dispose();return null;}
    }
    private ProtectedBetaDiscoverySnapshot RequireSnapshot()
    {
        if(_disposed||!_ui().UserOptedIn)throw new UnauthorizedAccessException("Automatic verified updates are not opted in.");
        var snapshot=ProtectedBetaDiscoveryReader.TryRead(_pin)??throw new UnauthorizedAccessException("Protected enrollment unavailable.");
        if(snapshot!=_enrollment||!snapshot.State.BetaUpdatesOptedIn||!_normal.Verify(()=>checked((uint)Environment.ProcessId)))throw new UnauthorizedAccessException("Protected enrollment or normal owner changed.");return snapshot;
    }
    private ProtectedBetaInstallState ReadProtectedState()=>RequireSnapshot().State;
    private BetaUpdateRunSnapshot Observe()
    {
        var ui=_ui();if(_disposed||!ui.UserOptedIn)return ui with { Bootstrap=BetaUpdateBootstrapState.ProtectedHelperUnavailable,UserOptedIn=false };
        try{
            var snapshot=RequireSnapshot();bool other;
            lock(_gate)other=BetaAllSessionClientGuard.IsClearWithCurrentNormalClient(_normal,_expectedHelper);
            bool maintenance=!BetaTransactionMaintenance.Active(BetaTransactionMaintenance.Marker)&&!BetaTransactionMaintenance.Active(BetaTransactionMaintenance.MachineInstallerMarker)&&!BetaTransactionMaintenance.Active(@"Global\SquadDock.Windows.Maintenance")&&!BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Maintenance");
            return ui with { Bootstrap=BetaUpdateBootstrapState.Ready,UserOptedIn=snapshot.State.BetaUpdatesOptedIn&&ui.UserOptedIn,InstalledPathVerified=true,CurrentUserVerified=true,
                OtherClientSession=other?BetaUpdateActivity.Clear:BetaUpdateActivity.Unknown,
                Maintenance=maintenance&&ui.Maintenance==BetaUpdateActivity.Clear?BetaUpdateActivity.Clear:BetaUpdateActivity.Unknown };
        }catch(Exception){return ui with { Bootstrap=BetaUpdateBootstrapState.ProtectedHelperUnavailable,InstalledPathVerified=false,CurrentUserVerified=false,OtherClientSession=BetaUpdateActivity.Unknown };}
    }
    private async Task<IBetaProtectedHandoffLease> RequestProtectedHandoffAsync(StagedBetaRelease release,Stream candidate,CancellationToken ct)
    {
        var snapshot=RequireSnapshot();ct.ThrowIfCancellationRequested();
        if(BetaUpdateRunPolicy.Evaluate(Observe() with {Progress=BetaUpdateProgress.AwaitingUac})!=BetaUpdateRunDecision.AwaitingUac||!candidate.CanRead||!candidate.CanSeek||candidate.Length!=release.Verified.Installer.Size||candidate.Position!=0)throw new InvalidOperationException("Normal client is no longer idle or candidate unavailable.");
        var helperIdentity=snapshot.State.HelperIdentity;
        ProtectedHelperClosure? helper=ProtectedHelperClosure.Probe(helperIdentity.ClosureSha256,helperIdentity.Protocol,ct);
        BetaAuthenticatedPipe.Listener? listener=null;Process? process=null;BetaPipeProcessProof? peer=null;BetaAuthenticatedPipe? pipe=null;
        try{
            if(!helper.Identity.ExecutionEnabledClaim)throw new UnauthorizedAccessException("Protected helper is disabled.");
            listener=new BetaAuthenticatedPipe.Listener();var correlation=listener.Correlation;
            string pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify);
            string directory=Path.Combine(pf,HelperPayloadProbePolicy.DirectoryName),path=Path.Combine(directory,HelperPayloadProbePolicy.Executable);
            if(!Path.IsPathFullyQualified(path)||!string.Equals(Path.GetFullPath(path),path,StringComparison.OrdinalIgnoreCase))throw new UnauthorizedAccessException("Exact installed helper path unavailable.");
            RequireSnapshot();ct.ThrowIfCancellationRequested();
            // File name and arguments are fixed trusted values; only public
            // correlation crosses command line. Ordinary ShellExecute runas
            // requests UAC; no bypass, shell command, or forced shutdown.
            var start=new ProcessStartInfo(path){UseShellExecute=true,Verb="runas",WorkingDirectory=directory,
                Arguments="--apply-verified-beta "+correlation.ServerPid.ToString(CultureInfo.InvariantCulture)+" "+correlation.Name};
            try{process=await Task.Run(()=>Process.Start(start),CancellationToken.None).ConfigureAwait(false)??throw new InvalidOperationException("Helper launch unavailable.");}
            catch(Win32Exception ex)when(ex.NativeErrorCode==1223){return new Rejected(BetaHelperOutcome.UacDenied);}
            ct.ThrowIfCancellationRequested();
            var expected=new BetaPipePeerExpectation(BetaPipeProcessProof.PidOf(process.SafeHandle),_normal.Expectation.SessionId,_normal.Expectation.AuthorizedNormalSid,BetaPipePeerRole.ElevatedInteractiveAdministrator);
            peer=BetaPipeProcessProof.HoldExpected(process.SafeHandle,expected);
            lock(_gate){if(_expectedHelper is not null)throw new InvalidOperationException("Another helper is already expected.");_expectedHelper=peer;}
            pipe=await listener.AcceptOnceAsync(process.SafeHandle,ct).ConfigureAwait(false);
            RequireSnapshot();if(BetaUpdateRunPolicy.Evaluate(Observe() with {Progress=BetaUpdateProgress.AwaitingUac})!=BetaUpdateRunDecision.AwaitingUac)throw new InvalidOperationException("Normal owner no longer idle after UAC.");
            var result=await pipe.TransferOnceAsync(release.Identity,release.ManifestBytes,release.SignatureBytes,candidate,ct).ConfigureAwait(false);
            if(result.Outcome!=BetaHelperOutcome.ProtectedReady)return new Rejected(result.Outcome);
            var owned=new HeldHandoff(this,result,peer,helper);pipe=null;peer=null;helper=null;return owned;
        }finally{pipe?.Dispose();listener?.Dispose();process?.Dispose();if(peer is not null)ReleaseExpected(peer);helper?.Dispose();}
    }
    private void ReleaseExpected(BetaPipeProcessProof peer){lock(_gate){if(ReferenceEquals(_expectedHelper,peer))_expectedHelper=null;peer.Dispose();}}
    private sealed class HeldHandoff(WindowsBetaNormalRuntime owner,IBetaProtectedHandoffLease lease,BetaPipeProcessProof peer,ProtectedHelperClosure helper):IBetaProtectedHandoffLease
    {
        public BetaHelperOutcome Outcome=>lease.Outcome;
        public Task<bool> ConfirmWaitForVoluntaryExitAsync(CancellationToken ct)=>lease.ConfirmWaitForVoluntaryExitAsync(ct);
        public Task<bool> CommitExitIntentAsync(CancellationToken ct)=>lease.CommitExitIntentAsync(ct);
        public Task AbortAsync(CancellationToken ct)=>lease.AbortAsync(ct);
        public async ValueTask DisposeAsync(){try{await lease.DisposeAsync().ConfigureAwait(false);}finally{owner.ReleaseExpected(peer);helper.Dispose();}}
    }
    private sealed class Rejected(BetaHelperOutcome outcome):IBetaProtectedHandoffLease
    { public BetaHelperOutcome Outcome=>outcome;public Task<bool> ConfirmWaitForVoluntaryExitAsync(CancellationToken ct)=>Task.FromResult(false);public Task<bool> CommitExitIntentAsync(CancellationToken ct)=>Task.FromResult(false);public Task AbortAsync(CancellationToken ct)=>Task.CompletedTask;public ValueTask DisposeAsync()=>ValueTask.CompletedTask; }
    private sealed class PrivateCandidate:IBetaUpdateCandidate
    {
        private readonly FileStream _stream;
        public Stream Content=>_stream;
        internal PrivateCandidate()
        {
            string root=Path.GetFullPath(Path.GetTempPath());
            if(!Path.IsPathFullyQualified(root)||root.StartsWith(@"\\",StringComparison.Ordinal)||!Directory.Exists(root)||(File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new IOException("Local candidate temp unavailable.");
            // Create-new private random ordinary file with DELETE_ON_CLOSE on
            // the exact handle; no caller path, path deletion or shared access.
            _stream=new FileStream(Path.Combine(root,"Squadock-Beta-"+Guid.NewGuid().ToString("N")+".tmp"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.Asynchronous|FileOptions.DeleteOnClose|FileOptions.SequentialScan);
        }
        public void Dispose()=>_stream.Dispose();
    }
    public async ValueTask DisposeAsync()
    {
        if(_disposed)return;try{await Coordinator.DisposeAsync().ConfigureAwait(false);}finally{_disposed=true;lock(_gate){_expectedHelper?.Dispose();_expectedHelper=null;}_client.Dispose();_normal.Dispose();}
    }
}
