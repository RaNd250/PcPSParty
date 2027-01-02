// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>UNWIRED fixed privileged update host. No command-line dispatch,
/// external key input, arbitrary path or installer argument. Future activation
/// requires an independently reviewed compiled SPKI and audited readiness.
/// No journal mutation until authenticated receipt, EOF, exact original exit
/// and independent all-session recheck.</summary>
internal static class WindowsBetaHelperHost
{
    // Deliberately absent in draft builds. Only reviewed helper source/build
    // can enroll the independently distributed trust root, never IPC/feed.
    private static ReadOnlySpan<byte> CompiledReleaseSpki=>[];
    private static bool AuditedHandoffReady=>false;
    private static readonly SemaphoreSlim Single=new(1,1);
    private const uint QueryAndSynchronize=0x00101000;

    // Exact future dispatch shape. No path, pin, URL, manifest or command
    // arguments beyond the fixed operation and canonical local rendezvous.
    internal static BetaPipeCorrelation? TryParseInvocation(string[] args)
    {
        if(args.Length!=3||args[0]!="--apply-verified-beta"||args[1].Length is <1 or >10||
            !uint.TryParse(args[1],NumberStyles.None,CultureInfo.InvariantCulture,out uint pid)||pid==0||
            args[1]!=pid.ToString(CultureInfo.InvariantCulture))return null;
        try{return BetaPipeCorrelation.Parse(args[2],pid);}
        catch(Exception){return null;}
    }
    internal static Task<BetaExecutionDisposition> RunInvocationAsync(string[] args,CancellationToken ct=default)
    {
        var correlation=TryParseInvocation(args);
        return correlation is null?Task.FromResult(BetaExecutionDisposition.Blocked):RunAsync(correlation,ct);
    }
    private static async Task<BetaExecutionDisposition> RunAsync(BetaPipeCorrelation correlation,CancellationToken ct=default)
    {
        byte[] pin=CompiledReleaseSpki.ToArray();
        // Fail before even opening a peer handle, pipe or protected store if
        // trust/readiness is absent. Program still only supports self-test.
        if(!AuditedHandoffReady||pin.Length is <1 or >2048||!OperatingSystem.IsWindows()||
            !Environment.Is64BitOperatingSystem||!Environment.Is64BitProcess||
            !Environment.UserInteractive||!ProtectedBetaStage.IsElevatedAdminOrSystem())
            return BetaExecutionDisposition.Blocked;
        if(!await Single.WaitAsync(0,CancellationToken.None).ConfigureAwait(false))return BetaExecutionDisposition.Busy;
        ProtectedBetaJournalStore? journal=null;ProtectedBetaStage? stage=null;
        ProtectedHelperClosure? helper=null;ProtectedRetainedBetaPackage? previous=null;
        BetaAuthenticatedPipe.AcceptedVoluntaryExit? accepted=null;
        BetaPipeProcessProof.NormalHealthToken? normalHealth=null;
        WindowsBetaUpdateRuntime? runtime=null;
        try
        {
            ct.ThrowIfCancellationRequested();
            using var identity=WindowsIdentity.GetCurrent();using var current=Process.GetCurrentProcess();
            string sid=identity.User?.Value??throw new UnauthorizedAccessException("Missing original elevated owner.");
            if(identity.IsSystem||!BetaPipePeerPolicy.IsCanonicalUserSid(sid)||current.SessionId<=0||
                correlation.ServerPid==0||correlation.ServerPid==checked((uint)current.Id))
                return BetaExecutionDisposition.Blocked;
            uint session=checked((uint)current.SessionId);
            // The correlation is only a rendezvous hint. Retain the actual
            // object with limited query/sync rights, then pipe independently
            // verifies its live kernel server PID, protected app path, token
            // role, session and same-account elevated helper identity.
            using var expected=OpenProcess(QueryAndSynchronize,false,correlation.ServerPid);
            if(expected.IsInvalid||BetaPipeProcessProof.PidOf(expected)!=correlation.ServerPid)
                return BetaExecutionDisposition.Blocked;
            using var pipe=BetaAuthenticatedPipe.ConnectElevated(correlation,expected);
            journal=ProtectedBetaJournalStore.OpenExisting();
            var head=BetaJournalCommit.Read(journal);
            if(head.State.Transaction is not null||!head.State.OptedIn||head.State.AuthorizedUserSid!=sid||
                !CryptographicOperations.FixedTimeEquals(SHA256.HashData(pin),Convert.FromHexString(head.State.PinnedKeySha256)))
                return BetaExecutionDisposition.Blocked;
            helper=ProtectedHelperClosure.Probe(head.State.HelperClosureSha256,head.State.HelperProtocol,ct);
            if(!helper.Identity.ExecutionEnabledClaim)return BetaExecutionDisposition.Blocked;
            previous=await ProtectedRetainedBetaPackage.OpenPreviousEvidenceAsync(journal,head,pin,ct).ConfigureAwait(false);
            if(previous.Artifact!=head.State.Current)return BetaExecutionDisposition.Blocked;
            using var verifier=new SignedBetaUpdate(pin,new BetaHelperIdentity(head.State.HelperProtocol,head.State.HelperClosureSha256));
            ProtectedBetaInstallState ReadExactIdle()
            {
                if(BetaJournalCommit.Read(journal)!=head||head.State.Transaction is not null||
                    !head.State.OptedIn||head.State.AuthorizedUserSid!=sid)
                    throw new UnauthorizedAccessException("Exact protected idle journal changed.");
                var s=head.State;return new(s.Current.Version,s.SerialFloor,s.OptedIn,new BetaHelperIdentity(s.HelperProtocol,s.HelperClosureSha256));
            }
            // Bound and authenticate original framed bytes; no key, path,
            // process, user SID or execution decision can come from the frame.
            using var transferTime=CancellationTokenSource.CreateLinkedTokenSource(ct);transferTime.CancelAfter(TimeSpan.FromMinutes(10));
            var input=await pipe.ReadOnceAsync(transferTime.Token).ConfigureAwait(false);
            if(input.Manifest.Length is <1 or >SignedBetaUpdate.MaxManifestBytes||
                input.Signature.Length is <1 or >SignedBetaUpdate.MaxSignatureBytes)
                return BetaExecutionDisposition.Blocked;
            byte[] manifest=input.Manifest.ToArray(),signature=input.Signature.ToArray();
            stage=await ProtectedBetaStage.CreateAsync(verifier,manifest,signature,input.Expected,ReadExactIdle,input.Payload,transferTime.Token).ConfigureAwait(false);
            var candidate=JournalArtifact.FromVerifiedManifest(stage.Manifest,manifest,signature);
            async Task<bool> ReverifyBeforeExit(CancellationToken token)
            {
                try
                {
                    _=ReadExactIdle();
                    using var freshHelper=ProtectedHelperClosure.Probe(head.State.HelperClosureSha256,head.State.HelperProtocol,token);
                    if(!freshHelper.Identity.ExecutionEnabledClaim||freshHelper.Identity!=helper.Identity||freshHelper.ClosureSha256!=helper.ClosureSha256)return false;
                    using var installed=ProtectedInstalledClosure.Probe(head.State.InstallId,head.State.Current,head.State.Current.PayloadClosureSha256,token);
                    if(!installed.Observation.EntireClosureVerified||installed.Observation.Artifact!=head.State.Current||
                        !await previous.VerifyEvidenceAsync(head,token).ConfigureAwait(false)||
                        !await stage.ReverifyBeforeJournalStageAsync(verifier,manifest,signature,input.Expected,ReadExactIdle,token).ConfigureAwait(false)||
                        JournalArtifact.FromVerifiedManifest(stage.Manifest,manifest,signature)!=candidate)
                        return false;
                    _=ReadExactIdle();token.ThrowIfCancellationRequested();return true;
                }
                catch(Exception){return false;}
            }
            // RespondOnce consumes full payload/trailer and independently
            // rechecks. It is not a journal Stage or an execution grant.
            await pipe.RespondOnceAsync(BetaPipeAcknowledgement.VerifiedStaging,ReverifyBeforeExit,ct).ConfigureAwait(false);
            var phase=await pipe.WaitForLeaseControlsAsync(
                (command,token)=>command is BetaLeaseCommand.WaitForVoluntaryExit or BetaLeaseCommand.CommitExitIntent or BetaLeaseCommand.ConfirmExitIntentReceipt?
                    ReverifyBeforeExit(token):Task.FromResult(false),
                async token=>
                {
                    // Only after the pipe has independently observed exact
                    // held normal process exit and final receipt/EOF. Never
                    // infer normal app/party idleness at earlier stages.
                    if(!await ReverifyBeforeExit(token).ConfigureAwait(false))return false;
                    uint helperPid=checked((uint)current.Id);
                    return !BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Running")&&
                        !BetaTransactionMaintenance.Active(BetaTransactionMaintenance.Marker)&&
                        !BetaTransactionMaintenance.Active(BetaTransactionMaintenance.MachineInstallerMarker)&&
                        !BetaTransactionMaintenance.Active(@"Global\SquadDock.Windows.Maintenance")&&
                        !BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Maintenance")&&BetaAllSessionClientGuard.IsClear(helperPid);
                },ct,evidence=>
                {
                    if(accepted is not null)throw new InvalidOperationException("Duplicate voluntary exit evidence.");
                    accepted=evidence;
                },captureNormalHealth:true).ConfigureAwait(false);
            if(phase!=BetaLeasePhase.ExitObservedAndReverified||accepted is null||!accepted.Verify())
                return BetaExecutionDisposition.Blocked;
            normalHealth=accepted.TakeNormalHealthToken();
            if(!accepted.MatchesOwner(normalHealth)||!normalHealth.MatchesProtectedOwner(sid,session)||
                !await ReverifyBeforeExit(ct).ConfigureAwait(false))
                return BetaExecutionDisposition.Blocked;
            // Runtime acquires the machine lease and performs full independent
            // post-exit check. Release duplicate retained proof only after its
            // own protected lease is established. Journal, stage, exit and
            // token ownership moves to runtime only on successful factory.
            runtime=await WindowsBetaUpdateRuntime.CreateAfterAcceptedExitAsync(journal,accepted,normalHealth,stage,pin,manifest,signature,input.Expected,ct).ConfigureAwait(false);
            journal=null;stage=null;accepted=null;normalHealth=null;
            await previous.DisposeAsync().ConfigureAwait(false);previous=null;
            helper.Dispose();helper=null;
            return await runtime.RunAsync(ct).ConfigureAwait(false);
        }
        catch(OperationCanceledException){return runtime is null?BetaExecutionDisposition.Cancelled:BetaExecutionDisposition.JournalNeedsInspection;}
        catch(Exception){return runtime is null?BetaExecutionDisposition.Blocked:BetaExecutionDisposition.JournalNeedsInspection;}
        finally
        {
            // Runtime's disposal explicitly retains the whole set of leases
            // when process/job completion is unconfirmed; never dispose its
            // transferred objects separately or automatically retry.
            try
            {
                if(runtime is not null)await runtime.DisposeAsync().ConfigureAwait(false);
                else{normalHealth?.Dispose();accepted?.Dispose();stage?.Dispose();journal?.Dispose();}
            }
            finally
            {
                try{if(previous is not null)await previous.DisposeAsync().ConfigureAwait(false);helper?.Dispose();}
                finally{Single.Release();}
            }
        }
    }

    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern SafeProcessHandle OpenProcess(uint rights,[MarshalAs(UnmanagedType.Bool)]bool inherit,uint pid);
}
