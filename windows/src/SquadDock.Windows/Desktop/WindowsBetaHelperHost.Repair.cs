// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>Separate UNWIRED explicit repair host. Only the exact recorded
/// previous package of the head-bound protected pending transaction. No
/// alternate version/package/path, key enrollment, recovery from arbitrary
/// interrupted state or automatic retry. Same compiled key as update host.</summary>
internal static partial class WindowsBetaHelperHost
{
    internal static BetaPipeCorrelation? TryParseRepairInvocation(string[] args)
    {
        if(args.Length!=2||args[0]!="--manual-repair-elevated"||args[1].Length is <1 or >128)return null;
        try{return BetaPipeCorrelation.ParseManualRepair(args[1]);}
        catch(Exception){return null;}
    }
    internal static Task<BetaExecutionDisposition> RunRepairInvocationAsync(string[] args,CancellationToken ct=default)
    {
        var correlation=TryParseRepairInvocation(args);
        return correlation is null?Task.FromResult(BetaExecutionDisposition.Blocked):RunRepairAsync(correlation,ct);
    }
    private static async Task<BetaExecutionDisposition> RunRepairAsync(BetaPipeCorrelation correlation,CancellationToken ct)
    {
        byte[] pin=CompiledReleaseSpki.ToArray();
        // Both independently audited readiness and separate manual recovery
        // activation must be explicitly present. No machine, journal, peer or
        // pipe access if default draft key/readiness/activation is disabled.
        if(!AuditedHandoffReady||!BetaManualRepairActivation.Enabled||pin.Length is <1 or >2048||
            !correlation.IsManualRepair||!OperatingSystem.IsWindows()||!Environment.Is64BitOperatingSystem||
            !Environment.Is64BitProcess||!Environment.UserInteractive||!ProtectedBetaStage.IsElevatedAdminOrSystem())
            return BetaExecutionDisposition.Blocked;
        if(!await Single.WaitAsync(0,CancellationToken.None).ConfigureAwait(false))return BetaExecutionDisposition.Busy;
        ProtectedBetaJournalStore? journal=null;ProtectedHelperClosure? helper=null;ProtectedRetainedBetaPackage? previous=null;
        BetaManualRepairPeer.AcceptedRepairExit? accepted=null;WindowsBetaRecoveryRuntime? runtime=null;
        try
        {
            ct.ThrowIfCancellationRequested();
            using var identity=WindowsIdentity.GetCurrent();using var current=Process.GetCurrentProcess();
            string sid=identity.User?.Value??throw new UnauthorizedAccessException("Missing elevated repair owner.");
            if(identity.IsSystem||!BetaPipePeerPolicy.IsCanonicalUserSid(sid)||current.SessionId<=0||
                correlation.ServerPid==0||correlation.ServerPid==checked((uint)current.Id))
                return BetaExecutionDisposition.Blocked;
            uint session=checked((uint)current.SessionId);
            journal=ProtectedBetaJournalStore.OpenExisting();
            var head=BetaJournalCommit.Read(journal);
            if(head.State.Transaction is not {Phase:BetaJournalPhase.Installing or BetaJournalPhase.VerifiedInstalled} tx||
                tx.Id==Guid.Empty||head.State.AuthorizedUserSid!=sid||
                !CryptographicOperations.FixedTimeEquals(SHA256.HashData(pin),Convert.FromHexString(head.State.PinnedKeySha256)))
                return BetaExecutionDisposition.Blocked;
            helper=ProtectedHelperClosure.Probe(head.State.HelperClosureSha256,head.State.HelperProtocol,ct);
            if(!helper.Identity.ExecutionEnabledClaim)return BetaExecutionDisposition.Blocked;
            previous=await ProtectedRetainedBetaPackage.OpenPreviousEvidenceAsync(journal,head,pin,ct).ConfigureAwait(false);
            if(previous.Artifact!=tx.Previous||BetaJournalCommit.Read(journal)!=head)return BetaExecutionDisposition.Blocked;
            // Under protected writer lock, same owner and exact pending head.
            // Peer first verifies protected local pipe ACL/kernel server, then
            // holds actual normal repair process and exact independent helper.
            using var peer=BetaManualRepairPeer.ConnectElevatedFromKernelRepairPeer(correlation,journal);
            accepted=await peer.ConfirmAndObserveRepairExitAsync(ct).ConfigureAwait(false);
            if(accepted is null||!accepted.Verify()||accepted.TransactionId!=tx.Id||accepted.OwnerSid!=sid||
                accepted.SessionId!=session||BetaJournalCommit.Read(journal)!=head)
                return BetaExecutionDisposition.Blocked;
            using(var fresh=ProtectedHelperClosure.Probe(head.State.HelperClosureSha256,head.State.HelperProtocol,ct))
            {
                if(!fresh.Identity.ExecutionEnabledClaim||fresh.Identity!=helper.Identity||fresh.ClosureSha256!=helper.ClosureSha256)
                    return BetaExecutionDisposition.Blocked;
            }
            if(!await previous.VerifyEvidenceAsync(head,ct).ConfigureAwait(false)||BetaJournalCommit.Read(journal)!=head||
                BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Running")||
                BetaTransactionMaintenance.Active(BetaTransactionMaintenance.Marker)||
                BetaTransactionMaintenance.Active(BetaTransactionMaintenance.MachineInstallerMarker)||
                BetaTransactionMaintenance.Active(@"Global\SquadDock.Windows.Maintenance")||
                BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Maintenance")||
                !BetaAllSessionClientGuard.IsClear(checked((uint)current.Id)))
                return BetaExecutionDisposition.Blocked;
            // Only here after both confirmations, correlated receipt/EOF and
            // exact held normal repair exit. Runtime independently reauths
            // exact prior package/owner and acquires the machine maintenance
            // lease. It takes the journal and accepted exit on success.
            runtime=await WindowsBetaRecoveryRuntime.CreateAfterAcceptedRepairExitAsync(journal,accepted,pin,ct).ConfigureAwait(false);
            journal=null;accepted=null;
            await previous.DisposeAsync().ConfigureAwait(false);previous=null;
            helper.Dispose();helper=null;
            return await runtime.RunAsync(ct).ConfigureAwait(false);
        }
        catch(OperationCanceledException){return runtime is null?BetaExecutionDisposition.Cancelled:BetaExecutionDisposition.JournalNeedsInspection;}
        catch(Exception){return runtime is null?BetaExecutionDisposition.Blocked:BetaExecutionDisposition.JournalNeedsInspection;}
        finally
        {
            // Runtime retains its exact leases when execution or health is
            // unconfirmed. Never dispose transferred resources separately.
            try
            {
                if(runtime is not null)await runtime.DisposeAsync().ConfigureAwait(false);
                else{accepted?.Dispose();journal?.Dispose();}
            }
            finally
            {
                try{if(previous is not null)await previous.DisposeAsync().ConfigureAwait(false);helper?.Dispose();}
                finally{Single.Release();}
            }
        }
    }
}
