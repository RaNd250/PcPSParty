// SPDX-License-Identifier: AGPL-3.0-or-later
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

internal static partial class WindowsBetaHelperHost
{
    private static bool EnrollmentReady()=>WindowsBetaEnrollmentActivation.Enabled&&AuditedHandoffReady&&CompiledReleaseSpki.Length is >=1 and <=2048&&
        !string.IsNullOrEmpty(WindowsBetaEnrollmentActivation.BaselineVersion)&&!string.IsNullOrEmpty(WindowsBetaEnrollmentActivation.BaselineSourceCommit);
    internal static bool TryParseEnrollmentInvocation(string[] args,out BetaPipeCorrelation? correlation)
    {
        correlation=null;if(args is not ["--manual-enrollment-elevated",var name])return false;
        try{correlation=BetaPipeCorrelation.ParseEnrollment(name);return correlation.IsEnrollment;}catch(Exception){return false;}
    }
    private static async Task WriteEnrollmentAsync(PipeStream pipe,byte[] challenge,BetaEnrollmentFrame frame,CancellationToken ct){await pipe.WriteAsync(BetaEnrollmentIntentCodec.Encode(challenge,frame),ct).ConfigureAwait(false);await pipe.FlushAsync(ct).ConfigureAwait(false);}
    private static async Task<BetaEnrollmentFrame> ReadEnrollmentAsync(PipeStream pipe,byte[] challenge,CancellationToken ct){byte[] frame=new byte[BetaEnrollmentIntentCodec.FrameBytes];await pipe.ReadExactlyAsync(frame,ct).ConfigureAwait(false);return BetaEnrollmentIntentCodec.Decode(frame,challenge);}
    private static bool NoEnrollmentMaintenance()=>!BetaTransactionMaintenance.Active(BetaTransactionMaintenance.Marker)&&!BetaTransactionMaintenance.Active(BetaTransactionMaintenance.MachineInstallerMarker)&&!BetaTransactionMaintenance.Active(@"Global\SquadDock.Windows.Maintenance")&&!BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Maintenance");
    // Normal asInvoker helper is independently manually installed from reviewed
    // bootstrap bundle. It never writes machine state; exactly this process must
    // voluntarily exit after fresh elevated accepted receipt. Program dispatch
    // remains disabled until independent interactive QA/owner approval.
    internal static async Task<int> RunNormalEnrollmentInvocationAsync(string[] args,CancellationToken ct=default)
    {
        if(args is not ["--manual-enrollment"]||!EnrollmentReady())return 5;
        try{
            using var normal=BetaPipeProcessProof.HoldCurrent(BetaPipePeerRole.NormalManualRepair);
            string pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify);string directory=Path.Combine(pf,HelperPayloadProbePolicy.DirectoryName),path=Path.Combine(directory,HelperPayloadProbePolicy.Executable);
            if(!Path.IsPathFullyQualified(path)||!NoEnrollmentMaintenance())return 5;
            using var inventoryHandle=ProtectedBetaStage.OpenInstalledReadFile(Path.Combine(directory,ManagedPayloadInventory.HelperFileName));
            using var inventoryStream=new FileStream(inventoryHandle,FileAccess.Read,65536,false);
            byte[] inventory=ProtectedInstalledClosure.ReadBounded(inventoryStream,ManagedPayloadInventory.MaxBytes);
            string helperDigest=Convert.ToHexString(SHA256.HashData(inventory)).ToLowerInvariant(),fingerprint=Convert.ToHexString(SHA256.HashData(CompiledReleaseSpki)).ToLowerInvariant();
            using var closure=ProtectedHelperClosure.Probe(helperDigest,BetaHelperIdentity.CurrentProtocol,ct);if(!closure.Identity.ExecutionEnabledClaim)return 5;
            string question="Enroll only the independently reviewed manually installed baseline. Check these values against your trusted bootstrap release/fixture:\n\nProject public-key SHA256: "+fingerprint+"\nHelper inventory SHA256: "+helperDigest+"\n\nClose active Squadock clients first. Windows will request ordinary administrator approval; automatic updates remain off after enrollment.";
            if(EnrollmentMessageBoxW(IntPtr.Zero,question,"Squadock manual enrollment",0x00000124)!=6)return 5;
            ct.ThrowIfCancellationRequested();if(!normal.Verify(()=>checked((uint)Environment.ProcessId))||!NoEnrollmentMaintenance())return 5;
            var correlation=BetaPipeCorrelation.CreateEnrollment(normal.Expectation.ExpectedPid);var challenge=BetaEnrollmentIntentCodec.KeyBoundChallenge(correlation,CompiledReleaseSpki);
            using var listener=BetaPipeNative.CreateServer(correlation,normal.Expectation.AuthorizedNormalSid);
            var start=new ProcessStartInfo(path){UseShellExecute=true,Verb="runas",WorkingDirectory=directory,Arguments="--manual-enrollment-elevated "+correlation.Name};
            using var helper=await Task.Run(()=>Process.Start(start),CancellationToken.None).ConfigureAwait(false)??throw new InvalidOperationException("Manual enrollment elevation unavailable.");
            var expected=new BetaPipePeerExpectation(BetaPipeProcessProof.PidOf(helper.SafeHandle),normal.Expectation.SessionId,normal.Expectation.AuthorizedNormalSid,BetaPipePeerRole.ElevatedInteractiveAdministrator);
            using var peer=BetaPipeProcessProof.HoldExpected(helper.SafeHandle,expected);
            using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);lifetime.CancelAfter(TimeSpan.FromMinutes(3));var token=lifetime.Token;
            await listener.WaitForConnectionAsync(token).ConfigureAwait(false);
            void Live(){token.ThrowIfCancellationRequested();if(!listener.IsConnected||!normal.Verify(()=>checked((uint)Environment.ProcessId))||!peer.Verify(()=>BetaPipeNative.ClientPid(listener.SafePipeHandle)))throw new UnauthorizedAccessException("Enrollment peer changed.");BetaPipeNative.VerifyHandle(listener.SafePipeHandle,normal.Expectation.AuthorizedNormalSid);}
            Live();await WriteEnrollmentAsync(listener,challenge,BetaEnrollmentFrame.Confirm,token).ConfigureAwait(false);var result=await ReadEnrollmentAsync(listener,challenge,token).ConfigureAwait(false);Live();
            if(result!=BetaEnrollmentFrame.Accepted)return 5;await WriteEnrollmentAsync(listener,challenge,BetaEnrollmentFrame.FinalReceipt,token).ConfigureAwait(false);
            // Fixed host dispatch returns this success to terminate this exact
            // normal helper with exit code zero; no app or other process is closed.
            return 0;
        }
        catch(Win32Exception ex)when(ex.NativeErrorCode==1223){return 5;}
        catch(Exception){return 5;}
    }
    // Actual fixed elevated peer. Baseline evidence is manually staged to a
    // protected sibling by the independently reviewed bootstrap installer, never
    // a caller path. No durable initial state until explicit confirmed owner
    // receipt/actual normal exit, signed baseline and installed closure/health.
    internal static async Task<int> RunEnrollmentInvocationAsync(string[] args,CancellationToken ct=default)
    {
        if(!EnrollmentReady()||!TryParseEnrollmentInvocation(args,out var correlation)||correlation is null)return 5;
        if(!await Single.WaitAsync(0,CancellationToken.None).ConfigureAwait(false))return 5;
        BetaPipeProcessProof.NormalHealthToken? normalHealth=null;
        try{
            ct.ThrowIfCancellationRequested();if(!NoEnrollmentMaintenance())return 5;
            using var local=BetaPipeProcessProof.HoldCurrent(BetaPipePeerRole.ElevatedInteractiveAdministrator);
            using var evidence=ProtectedBootstrapEvidence.Open(WindowsBetaEnrollmentActivation.BaselineVersion,WindowsBetaEnrollmentActivation.BaselineSourceCommit,ct);
            string fingerprint=Convert.ToHexString(SHA256.HashData(CompiledReleaseSpki)).ToLowerInvariant();
            using var helper=ProtectedHelperClosure.Probe(evidence.HelperIdentity.ClosureSha256,evidence.HelperIdentity.Protocol,ct);
            if(!helper.Identity.ExecutionEnabledClaim)return 5;
            // Authentication before presenting exact candidate identity; full
            // canonical same-version/bootstrap/installer hash follows under
            // confirmed owner authorization and concrete native absence guard.
            using(var rsa=RSA.Create()){rsa.ImportSubjectPublicKeyInfo(CompiledReleaseSpki,out int used);if(used!=CompiledReleaseSpki.Length||rsa.KeySize<3072||!rsa.VerifyData(evidence.Manifest,evidence.Signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pss))return 5;}
            bool metadata=WindowsBetaEnrollmentActivation.IsReviewedLocalFixture(evidence.Identity,evidence.InstallerSha256,evidence.HelperIdentity.ClosureSha256);
            if(!metadata){using var publicRelease=new SignedBetaReleaseClient(CompiledReleaseSpki.ToArray(),evidence.HelperIdentity);metadata=await publicRelease.VerifyBootstrapReleaseMetadataAsync(evidence.Identity,evidence.Manifest,evidence.Signature,evidence.InstallerSha256,ct).ConfigureAwait(false);}
            if(!metadata)return 5;
            using var pipe=BetaPipeNative.ConnectClient(correlation,local.Expectation.AuthorizedNormalSid);
            uint pid=BetaPipeNative.ServerPid(pipe.SafePipeHandle);if(pid==0||pid!=correlation.ServerPid)return 5;
            using var peer=BetaPipeProcessProof.HoldKernelRepairPeer(pipe.SafePipeHandle,new(pid,local.Expectation.SessionId,local.Expectation.AuthorizedNormalSid,BetaPipePeerRole.NormalManualRepair));
            using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);lifetime.CancelAfter(TimeSpan.FromMinutes(3));var token=lifetime.Token;var challenge=BetaEnrollmentIntentCodec.KeyBoundChallenge(correlation,CompiledReleaseSpki);
            void Live(){token.ThrowIfCancellationRequested();if(!pipe.IsConnected||!local.Verify(()=>checked((uint)Environment.ProcessId))||!peer.Verify(()=>BetaPipeNative.ServerPid(pipe.SafePipeHandle))||!NoEnrollmentMaintenance())throw new UnauthorizedAccessException("Manual enrollment peer changed.");BetaPipeNative.VerifyHandle(pipe.SafePipeHandle,local.Expectation.AuthorizedNormalSid);evidence.VerifyFresh();}
            Live();if(await ReadEnrollmentAsync(pipe,challenge,token).ConfigureAwait(false)!=BetaEnrollmentFrame.Confirm)return 5;Live();
            string question="Enroll this independently authenticated baseline only:\n"+evidence.Identity.Tag+"\nSource: "+evidence.Identity.SourceCommit+"\nInstaller SHA256: "+evidence.InstallerSha256+"\nPublic-key SHA256: "+fingerprint+"\nHelper SHA256: "+evidence.HelperIdentity.ClosureSha256+"\n\nCompare these with the trusted bootstrap release/fixture. Automatic updates remain OFF.";
            if(EnrollmentMessageBoxW(IntPtr.Zero,question,"Squadock protected baseline enrollment",0x00000124)!=6){await WriteEnrollmentAsync(pipe,challenge,BetaEnrollmentFrame.Rejected,token).ConfigureAwait(false);return 5;}
            Live();normalHealth=peer.CaptureRepairHealthToken(()=>BetaPipeNative.ServerPid(pipe.SafePipeHandle));Live();
            await WriteEnrollmentAsync(pipe,challenge,BetaEnrollmentFrame.Accepted,token).ConfigureAwait(false);
            using var exitWindow=CancellationTokenSource.CreateLinkedTokenSource(token);exitWindow.CancelAfter(TimeSpan.FromSeconds(30));
            if(await ReadEnrollmentAsync(pipe,challenge,exitWindow.Token).ConfigureAwait(false)!=BetaEnrollmentFrame.FinalReceipt)return 5;
            // Normal peer may immediately exit after receipt. The held process
            // and clean transport EOF are mandatory; no arbitrary process kill.
            byte[] end=new byte[1];if(await pipe.ReadAsync(end,exitWindow.Token).ConfigureAwait(false)!=0||!await peer.WaitForHeldRepairExitAsync(exitWindow.Token).ConfigureAwait(false))return 5;
            using var exited=peer.DuplicateCompletedRepairExit();
            if(!BetaPipeProcessProof.CompletedNormalExit(exited,pid)||!BetaAllSessionClientGuard.IsClear(checked((uint)Environment.ProcessId))||!NoEnrollmentMaintenance())return 5;
            string sid=local.Expectation.AuthorizedNormalSid;uint session=local.Expectation.SessionId;Guid installId=Guid.NewGuid();var health=normalHealth;
            if(!health.MatchesProtectedOwner(sid,session))return 5;
            // The concrete native adapter owns the exclusive marker and actual
            // positive journal absence; callbacks never assert ownership/idle
            // or absence from a caller boolean. Signed package and helper files
            // remain held and rechecked for the entire enrollment transaction.
            bool OwnerLive()=>local.Verify(()=>checked((uint)Environment.ProcessId))&&BetaPipeProcessProof.CompletedNormalExit(exited,pid)&&health.MatchesProtectedOwner(sid,session);
            HelperLifecycleAuthority ObserveOwner(){evidence.VerifyFresh();bool same=OwnerLive();return new(installId,sid,same,same,same,same,false,false,false,false);}
            BetaBootstrapEnrollmentAuthorization ObserveBootstrap(){evidence.VerifyFresh();return new(OwnerLive(),false,false,metadata,fingerprint,evidence.HelperIdentity);}
            var inputs=new ManualBetaEnrollmentInputs(installId,sid,session,WindowsBetaEnrollmentActivation.BaselineVersion,WindowsBetaEnrollmentActivation.BaselineSourceCommit,CompiledReleaseSpki.ToArray(),evidence.HelperIdentity,evidence.Inventory,evidence.Identity,evidence.Manifest,evidence.Signature,evidence.Installer);
            var enrolled=await ProtectedBetaEnrollment.CreateNewAsync(inputs,ObserveOwner,ObserveBootstrap,health,ct).ConfigureAwait(false);
            return enrolled.State.OptedIn?5:0;
        }
        catch(Exception){return 5;}
        finally{if(!BetaPipeProcessProof.NormalHealthToken.HasUnconfirmedHealth)normalHealth?.Dispose();Single.Release();}
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="MessageBoxW",ExactSpelling=true)]private static extern int EnrollmentMessageBoxW(IntPtr owner,string text,string caption,uint type);
}
