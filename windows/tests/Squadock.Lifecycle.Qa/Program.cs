// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Security.Principal;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;
/// <summary>Separate exact externally reviewed QA host. No supported action
/// except explicit enrolled-owner helper removal from an authenticated normal
/// fixture helper that actually exits. Never installs app/helper or retires journal.</summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if(args is not ["--qa-remove-owned-helper-elevated",var pipeName])return 5;
        try
        {
            byte[] pin=QaLifecycleClosure.CompiledPin();
            var correlation=BetaPipeCorrelation.ParseEnrollment(pipeName);
            using var closure=QaLifecycleClosure.Probe(requireExactManifestPin:false);
            using var identity=WindowsIdentity.GetCurrent();using var process=Process.GetCurrentProcess();
            string sid=identity.User?.Value??"";uint session=checked((uint)process.SessionId);
            if(!Environment.UserInteractive||identity.IsSystem||session==0||!ProtectedBetaStage.IsElevatedAdminOrSystem()||
                !ProtectedBetaJournalAnchor.EligibleReaderSid(sid)||!QaLifecycleProtocol.IdleMaintenance())return 5;
            using var self=BetaPipeProcessProof.QaLifecyclePeer.HoldCurrent(closure,sid,session);
            var anchor=ProtectedNormalRepairConfirmation.ReadAnchor(sid);
            if(anchor.HasPendingTransaction||anchor.PinnedKeySha256!=QaLifecycleClosure.Digest(pin))return 5;
            using var enrolled=ProtectedHelperClosure.Probe(anchor.HelperClosureSha256,anchor.HelperProtocol);
            using var pipe=BetaPipeNative.ConnectClient(correlation,sid);
            uint pid=BetaPipeNative.ServerPid(pipe.SafePipeHandle);if(pid==0||pid!=correlation.ServerPid)return 5;
            using var peer=BetaPipeProcessProof.HoldKernelRepairPeer(pipe.SafePipeHandle,new(pid,session,sid,BetaPipePeerRole.NormalManualRepair));
            using var lifetime=new CancellationTokenSource(TimeSpan.FromMinutes(3));var token=lifetime.Token;
            byte[] challenge=QaLifecycleProtocol.Challenge(correlation,anchor,closure.ManifestSha256);
            void Live()
            {
                token.ThrowIfCancellationRequested();BetaPipeNative.VerifyHandle(pipe.SafePipeHandle,sid);
                if(!pipe.IsConnected||!self.Verify(()=>checked((uint)Environment.ProcessId))||
                    !peer.Verify(()=>BetaPipeNative.ServerPid(pipe.SafePipeHandle))||ProtectedNormalRepairConfirmation.ReadAnchor(sid)!=anchor||
                    !QaLifecycleProtocol.IdleMaintenance())throw new UnauthorizedAccessException("QA external removal peer/anchor changed.");
            }
            Live();if(await QaLifecycleProtocol.Read(pipe,challenge,token).ConfigureAwait(false)!=BetaEnrollmentFrame.Confirm)return 5;Live();
            string question="DISPOSABLE QA ONLY: verify this exact reviewed external host manifest SHA256 "+closure.ManifestSha256+
                ". Revoke update consent and remove only the owned helper for this idle enrolled install? Preserve the app, all user data, protected journal floor "+anchor.SerialFloor+" and retained previous packages.";
            if(!QaLifecycleProtocol.Confirm(question,"Squadock QA elevated removal confirmation"))
            {await QaLifecycleProtocol.Write(pipe,challenge,BetaEnrollmentFrame.Rejected,token).ConfigureAwait(false);return 5;}
            Live();using var health=peer.CaptureRepairHealthToken(()=>BetaPipeNative.ServerPid(pipe.SafePipeHandle));Live();
            await QaLifecycleProtocol.Write(pipe,challenge,BetaEnrollmentFrame.Accepted,token).ConfigureAwait(false);
            using var exitWindow=CancellationTokenSource.CreateLinkedTokenSource(token);exitWindow.CancelAfter(TimeSpan.FromSeconds(30));
            if(await QaLifecycleProtocol.Read(pipe,challenge,exitWindow.Token).ConfigureAwait(false)!=BetaEnrollmentFrame.FinalReceipt)return 5;
            byte[] end=new byte[1];
            if(await pipe.ReadAsync(end,exitWindow.Token).ConfigureAwait(false)!=0||!await peer.WaitForHeldRepairExitAsync(exitWindow.Token).ConfigureAwait(false))return 5;
            using var exited=peer.DuplicateCompletedRepairExit();
            // The normal helper has actually exited. Drop both our verified
            // helper image/closure handles BEFORE cleanup; only exact process
            // exit handle, owner token, external reviewed tool closure remain.
            peer.Dispose();enrolled.Dispose();pipe.Dispose();
            if(!BetaPipeProcessProof.CompletedNormalExit(exited,pid)||!BetaAllSessionClientGuard.IsClear()||
                !health.MatchesProtectedOwner(sid,session)||ProtectedNormalRepairConfirmation.ReadAnchor(sid)!=anchor||!QaLifecycleProtocol.IdleMaintenance())return 5;
            HelperLifecycleAuthority ObserveOwner()
            {
                bool exact=self.Verify(()=>checked((uint)Environment.ProcessId))&&BetaPipeProcessProof.CompletedNormalExit(exited,pid)&&health.MatchesProtectedOwner(sid,session);
                bool helpersAbsent=exact&&BetaAllSessionClientGuard.IsClear();
                // Actual adapter derives owned marker + all-client idle; we can
                // prove original helper exit and no foreign running helper.
                // Any unknown external handle also fails its exclusive delete.
                return new(anchor.InstallId,sid,exact,exact,exact,exact,false,helpersAbsent,helpersAbsent,false);
            }
            var head=await ProtectedBetaEnrollment.RemoveOwnedHelperAsync(anchor.InstallId,sid,session,health,ObserveOwner,token).ConfigureAwait(false);
            if(head.State.OptedIn||head.State.Transaction is not null||head.State.SerialFloor!=anchor.SerialFloor||
                head.State.InstallId!=anchor.InstallId||ProtectedNormalRepairConfirmation.ReadAnchor(sid)!=ProtectedBetaJournalAnchor.From(head))
                throw new InvalidOperationException("Removed helper without preserving protected enrollment.");
            string programFiles=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify);
            if(Directory.EnumerateFileSystemEntries(programFiles).Any(x=>Path.GetFileName(x).Equals(HelperPayloadProbePolicy.DirectoryName,StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Exact owned helper root remains after cleanup.");
            // Prove durable retained package after removal, not merely that the
            // old path still exists. No recovery/installation is authorized.
            using var reopened=ProtectedBetaJournalStore.OpenExisting();
            if(BetaJournalCommit.Read(reopened)!=head)throw new IOException("Protected journal changed after cleanup.");
            await using var previous=await ProtectedRetainedBetaPackage.OpenPreviousEvidenceAsync(reopened,head,pin,token).ConfigureAwait(false);
            if(previous.Artifact!=head.State.Current||!await previous.VerifyEvidenceAsync(head,token).ConfigureAwait(false))
                throw new IOException("Exact retained previous evidence missing after removal.");
            using var app=ProtectedInstalledClosure.Probe(head.State.InstallId,head.State.Current,head.State.Current.PayloadClosureSha256,token);
            if(!app.Observation.EntireClosureVerified)throw new IOException("Installed application closure changed during helper cleanup.");
            QaLifecycleProtocol.Notice("QA PASS: owned helper removed, consent revoked, protected serial floor and exact retained baseline preserved. Installed app closure unchanged.");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine("QA helper removal stopped: "+ex.Message);
            QaLifecycleProtocol.Notice("QA removal stopped. Do not retry automatically or delete protected journal/state. Review actual result.");
            return 5;
        }
    }
}
