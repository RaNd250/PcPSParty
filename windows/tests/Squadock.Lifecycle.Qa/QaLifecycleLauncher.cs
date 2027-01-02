// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.ComponentModel;
using System.Security.Cryptography;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;
/// <summary>Link ONLY into separately built fixture helper, never ordinary app
/// or production helper dispatch. No synthetic owner/token or approval flags.</summary>
internal static class QaLifecycleLauncher
{
    internal static async Task<int> RunNormalAsync(string[] args,CancellationToken ct=default)
    {
        if(args is not ["--qa-remove-owned-helper"])return 5;
        try
        {
            byte[] pin=QaLifecycleClosure.CompiledPin();
            using var normal=BetaPipeProcessProof.HoldCurrent(BetaPipePeerRole.NormalManualRepair);
            string sid=normal.Expectation.AuthorizedNormalSid;uint session=normal.Expectation.SessionId;
            var anchor=ProtectedNormalRepairConfirmation.ReadAnchor(sid);
            if(anchor.HasPendingTransaction||anchor.PinnedKeySha256!=QaLifecycleClosure.Digest(pin)||!QaLifecycleProtocol.IdleMaintenance())return 5;
            using var installed=ProtectedHelperClosure.Probe(anchor.HelperClosureSha256,anchor.HelperProtocol,ct);
            using var external=QaLifecycleClosure.Probe(requireExactManifestPin:true,ct);
            string question="DISPOSABLE QA ONLY. Remove only the enrolled Squadock helper after revoking its update consent? The app, protected journal/serial floor, retained packages and user data remain. Close all other Squadock sessions. Windows will ask for ordinary administrator approval.\n\nReviewed external tool manifest SHA256: "+external.ManifestSha256+"\nProtected floor: "+anchor.SerialFloor;
            if(!QaLifecycleProtocol.Confirm(question,"Squadock QA manual helper removal"))return 5;
            if(ProtectedNormalRepairConfirmation.ReadAnchor(sid)!=anchor||!normal.Verify(()=>checked((uint)Environment.ProcessId))||!QaLifecycleProtocol.IdleMaintenance())return 5;
            var correlation=BetaPipeCorrelation.CreateEnrollment(normal.Expectation.ExpectedPid);
            byte[] challenge=QaLifecycleProtocol.Challenge(correlation,anchor,external.ManifestSha256);
            using var listener=BetaPipeNative.CreateServer(correlation,sid);
            var start=new ProcessStartInfo(external.Image){UseShellExecute=true,Verb="runas",WorkingDirectory=external.Root,Arguments="--qa-remove-owned-helper-elevated "+correlation.Name};
            using var actual=await Task.Run(()=>Process.Start(start),CancellationToken.None).ConfigureAwait(false)??throw new InvalidOperationException("QA ordinary elevation launch denied.");
            using var elevated=BetaPipeProcessProof.QaLifecyclePeer.HoldExpected(actual.SafeHandle,external,sid,session);
            using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);lifetime.CancelAfter(TimeSpan.FromMinutes(3));var token=lifetime.Token;
            await listener.WaitForConnectionAsync(token).ConfigureAwait(false);
            void Live()
            {
                token.ThrowIfCancellationRequested();BetaPipeNative.VerifyHandle(listener.SafePipeHandle,sid);
                if(!listener.IsConnected||!normal.Verify(()=>checked((uint)Environment.ProcessId))||
                    !elevated.Verify(()=>BetaPipeNative.ClientPid(listener.SafePipeHandle))||ProtectedNormalRepairConfirmation.ReadAnchor(sid)!=anchor||
                    !QaLifecycleProtocol.IdleMaintenance())throw new UnauthorizedAccessException("QA removal peer/anchor changed.");
            }
            Live();await QaLifecycleProtocol.Write(listener,challenge,BetaEnrollmentFrame.Confirm,token).ConfigureAwait(false);
            var reply=await QaLifecycleProtocol.Read(listener,challenge,token).ConfigureAwait(false);Live();
            if(reply!=BetaEnrollmentFrame.Accepted)return 5;
            await QaLifecycleProtocol.Write(listener,challenge,BetaEnrollmentFrame.FinalReceipt,token).ConfigureAwait(false);
            // Fixture helper dispatcher MUST exit normally immediately upon
            // this result; external host authenticates the held actual exit.
            return 0;
        }
        catch(Win32Exception ex)when(ex.NativeErrorCode==1223){return 5;}
        catch(Exception ex){Console.Error.WriteLine("QA removal refused: "+ex.Message);return 5;}
    }
}
