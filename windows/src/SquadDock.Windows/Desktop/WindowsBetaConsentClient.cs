// SPDX-License-Identifier: AGPL-3.0-or-later
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>Fixed normal owner checkbox bridge. A local preference is not a
/// protected opt-in; enabling requires exact durable helper confirmation. On
/// cancellation or denial the caller leaves local opt-in OFF. No app shutdown.</summary>
internal static class WindowsBetaConsentClient
{
    internal static async Task<BetaConsentOutcome> RequestAsync(ReadOnlyMemory<byte> independentlyCompiledSpki,bool desired,CancellationToken ct=default)
    {
        if(!WindowsBetaConsentActivation.Enabled||independentlyCompiledSpki.Length is <1 or >2048)return BetaConsentOutcome.Unavailable;
        byte[] pin=independentlyCompiledSpki.ToArray();var before=ProtectedBetaDiscoveryReader.TryReadEnrollment(pin,ct);
        if(before is null)return BetaConsentOutcome.Unavailable;
        if(before.State.BetaUpdatesOptedIn==desired)return BetaConsentOutcome.AlreadySet;
        try{
            using var normal=BetaPipeProcessProof.HoldCurrent(BetaPipePeerRole.NormalInteractiveUser);
            using var helperClosure=ProtectedHelperClosure.Probe(before.State.HelperIdentity.ClosureSha256,before.State.HelperIdentity.Protocol,ct);
            if(!helperClosure.Identity.ExecutionEnabledClaim)return BetaConsentOutcome.Unavailable;
            var correlation=BetaPipeCorrelation.CreateConsent(normal.Expectation.ExpectedPid);var challenge=BetaConsentIntentCodec.HeadBoundChallenge(correlation,before.HeadSha256);
            using var listener=BetaPipeNative.CreateServer(correlation,normal.Expectation.AuthorizedNormalSid);
            string pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolderOption.DoNotVerify);
            string directory=Path.Combine(pf,HelperPayloadProbePolicy.DirectoryName),path=Path.Combine(directory,HelperPayloadProbePolicy.Executable);
            if(!Path.IsPathFullyQualified(path)||!string.Equals(Path.GetFullPath(path),path,StringComparison.OrdinalIgnoreCase))return BetaConsentOutcome.Unavailable;
            if(ProtectedBetaDiscoveryReader.TryReadEnrollment(pin,ct)!=before||!normal.Verify(()=>checked((uint)Environment.ProcessId)))return BetaConsentOutcome.Unavailable;
            ct.ThrowIfCancellationRequested();
            // Fixed independently pinned installed image; only nonce correlation
            // on command line. Desired consent travels in bounded local frame.
            var start=new ProcessStartInfo(path){UseShellExecute=true,Verb="runas",WorkingDirectory=directory,Arguments="--beta-consent-elevated "+correlation.Name};
            using var helper=await Task.Run(()=>Process.Start(start),CancellationToken.None).ConfigureAwait(false)??throw new InvalidOperationException("Consent elevation unavailable.");
            ct.ThrowIfCancellationRequested();var expectation=new BetaPipePeerExpectation(BetaPipeProcessProof.PidOf(helper.SafeHandle),normal.Expectation.SessionId,normal.Expectation.AuthorizedNormalSid,BetaPipePeerRole.ElevatedInteractiveAdministrator);
            using var peer=BetaPipeProcessProof.HoldExpected(helper.SafeHandle,expectation);
            using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);lifetime.CancelAfter(TimeSpan.FromMinutes(2));var token=lifetime.Token;
            await listener.WaitForConnectionAsync(token).ConfigureAwait(false);
            void Live(bool requireOld)
            {
                if(!listener.IsConnected||!normal.Verify(()=>checked((uint)Environment.ProcessId))||!peer.Verify(()=>BetaPipeNative.ClientPid(listener.SafePipeHandle)))throw new UnauthorizedAccessException("Consent peer changed.");
                BetaPipeNative.VerifyHandle(listener.SafePipeHandle,normal.Expectation.AuthorizedNormalSid);
                if(requireOld&&ProtectedBetaDiscoveryReader.TryReadEnrollment(pin,token)!=before)throw new UnauthorizedAccessException("Protected consent enrollment changed.");
            }
            Live(true);
            await BetaConsentPipeFrames.WriteAsync(listener,challenge,desired?BetaConsentFrame.Enable:BetaConsentFrame.Disable,token).ConfigureAwait(false);
            var acknowledged=await BetaConsentPipeFrames.ReadAsync(listener,challenge,token).ConfigureAwait(false);Live(true);
            if(acknowledged==BetaConsentFrame.Rejected)return BetaConsentOutcome.Denied;
            if(acknowledged!=BetaConsentFrame.Accepted)throw new InvalidDataException("Invalid consent acknowledgement.");
            await BetaConsentPipeFrames.WriteAsync(listener,challenge,BetaConsentFrame.FinalReceipt,token).ConfigureAwait(false);
            var committed=await BetaConsentPipeFrames.ReadAsync(listener,challenge,token).ConfigureAwait(false);Live(false);
            if(committed!=BetaConsentFrame.Committed)throw new InvalidDataException("Durable consent confirmation unavailable.");
            var after=ProtectedBetaDiscoveryReader.TryReadEnrollment(pin,token);
            if(after is null||after.InstallId!=before.InstallId||after.Revision!=checked(before.Revision+1)||after.HeadSha256==before.HeadSha256||after.State.Version!=before.State.Version||after.State.SerialFloor!=before.State.SerialFloor||after.State.HelperIdentity!=before.State.HelperIdentity||after.State.BetaUpdatesOptedIn!=desired)throw new InvalidDataException("Protected consent readback differs.");
            return BetaConsentOutcome.Committed;
        }
        catch(Win32Exception ex)when(ex.NativeErrorCode==1223){return BetaConsentOutcome.Denied;}
        catch(OperationCanceledException){return BetaConsentOutcome.Denied;}
        catch(Exception){return BetaConsentOutcome.Failed;}
    }
}
