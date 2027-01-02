// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

internal static partial class WindowsBetaHelperHost
{
    internal static bool TryParseConsentInvocation(string[] args,out BetaPipeCorrelation? correlation)
    {
        correlation=null;if(args is not ["--beta-consent-elevated",var name])return false;
        try{correlation=BetaPipeCorrelation.ParseConsent(name);return correlation.IsConsent;}catch(Exception){return false;}
    }
    /// <summary>Purpose-limited machine consent command. No downloaded bytes,
    /// no install, no app termination. Explicit same-owner ordinary elevation
    /// and second elevated default-No confirmation before exact journal commit.
    /// Dispatch disabled until the separate interactive QA gate is accepted.</summary>
    internal static async Task<int> RunConsentInvocationAsync(string[] args,CancellationToken ct=default)
    {
        if(!WindowsBetaConsentActivation.Enabled||!AuditedHandoffReady||CompiledReleaseSpki.Length is <1 or >2048||!TryParseConsentInvocation(args,out var correlation)||correlation is null)return 5;
        if(!await Single.WaitAsync(0,CancellationToken.None).ConfigureAwait(false))return 5;
        try{
            ct.ThrowIfCancellationRequested();using var journal=ProtectedBetaJournalStore.OpenExisting();var head=BetaJournalCommit.Read(journal);
            using var local=BetaPipeProcessProof.HoldCurrent(BetaPipePeerRole.ElevatedInteractiveAdministrator);
            if(head.State.Transaction is not null||head.State.AuthorizedUserSid!=local.Expectation.AuthorizedNormalSid||!CryptographicOperations.FixedTimeEquals(SHA256.HashData(CompiledReleaseSpki),Convert.FromHexString(head.State.PinnedKeySha256))||!NoConsentMaintenance())return 5;
            using var helper=ProtectedHelperClosure.Probe(head.State.HelperClosureSha256,head.State.HelperProtocol,ct);if(!helper.Identity.ExecutionEnabledClaim)return 5;
            using var pipe=BetaPipeNative.ConnectClient(correlation,local.Expectation.AuthorizedNormalSid);
            uint pid=BetaPipeNative.ServerPid(pipe.SafePipeHandle);if(pid==0||pid!=correlation.ServerPid)return 5;
            using var peer=BetaPipeProcessProof.HoldKernelNormalPeer(pipe.SafePipeHandle,new(pid,local.Expectation.SessionId,local.Expectation.AuthorizedNormalSid,BetaPipePeerRole.NormalInteractiveUser));
            using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);lifetime.CancelAfter(TimeSpan.FromMinutes(2));var token=lifetime.Token;
            byte[] challenge=BetaConsentIntentCodec.HeadBoundChallenge(correlation,head.HeadSha256);
            void Live()
            {
                token.ThrowIfCancellationRequested();if(!pipe.IsConnected||!local.Verify(()=>checked((uint)Environment.ProcessId))||!peer.Verify(()=>BetaPipeNative.ServerPid(pipe.SafePipeHandle))||BetaJournalCommit.Read(journal)!=head||!NoConsentMaintenance())throw new UnauthorizedAccessException("Consent peer/head changed.");
                BetaPipeNative.VerifyHandle(pipe.SafePipeHandle,local.Expectation.AuthorizedNormalSid);
                using var fresh=ProtectedHelperClosure.Probe(head.State.HelperClosureSha256,head.State.HelperProtocol,token);if(!fresh.Identity.ExecutionEnabledClaim||fresh.Identity!=helper.Identity||fresh.ClosureSha256!=helper.ClosureSha256)throw new UnauthorizedAccessException("Enrolled helper closure changed.");
            }
            Live();var request=await BetaConsentPipeFrames.ReadAsync(pipe,challenge,token).ConfigureAwait(false);Live();
            if(request is not (BetaConsentFrame.Enable or BetaConsentFrame.Disable))throw new InvalidDataException("Unknown consent intent.");
            bool desired=request==BetaConsentFrame.Enable;
            string question=desired?"Enable automatic updates verified by the pinned Squadock project signing key for this account? Installation still requires idle app state and ordinary Windows elevation.":"Disable verified automatic Squadock updates for this account?";
            // Actual fresh explicit owner interaction in the elevated fixed helper.
            // No inference that Windows displayed a particular UAC policy prompt.
            if(MessageBoxW(IntPtr.Zero,question,"Squadock verified update preference",0x00000124)!=6)
            {await BetaConsentPipeFrames.WriteAsync(pipe,challenge,BetaConsentFrame.Rejected,token).ConfigureAwait(false);return 5;}
            Live();await BetaConsentPipeFrames.WriteAsync(pipe,challenge,BetaConsentFrame.Accepted,token).ConfigureAwait(false);
            if(await BetaConsentPipeFrames.ReadAsync(pipe,challenge,token).ConfigureAwait(false)!=BetaConsentFrame.FinalReceipt)return 5;
            Live();var consent=new JournalConsentAuthorization(head.State.Revision,head.State.InstallId,head.State.AuthorizedUserSid,head.State.PinnedKeySha256,new(head.State.HelperProtocol,head.State.HelperClosureSha256),true,true,true,desired,true);
            var next=BetaInstallJournal.SetOptInFromConfirmedOwner(head.State,consent,desired);
            if(next.Revision==head.State.Revision||next.OptedIn!=desired)return 5; // normal caller returns AlreadySet without UAC; no ambiguous no-op
            var confirmed=BetaJournalCommit.Commit(journal,head,next);if(confirmed.State.OptedIn!=desired||confirmed.State!=next)return 5;
            await BetaConsentPipeFrames.WriteAsync(pipe,challenge,BetaConsentFrame.Committed,token).ConfigureAwait(false);return 0;
        }catch(Exception){return 5;}finally{Single.Release();}
    }
    private static bool NoConsentMaintenance()=>!BetaTransactionMaintenance.Active(BetaTransactionMaintenance.Marker)&&!BetaTransactionMaintenance.Active(BetaTransactionMaintenance.MachineInstallerMarker)&&!BetaTransactionMaintenance.Active(@"Global\SquadDock.Windows.Maintenance")&&!BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Maintenance");
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern int MessageBoxW(IntPtr owner,string text,string caption,uint type);
}
