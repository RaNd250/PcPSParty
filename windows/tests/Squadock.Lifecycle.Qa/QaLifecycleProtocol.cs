// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;
internal static class QaLifecycleProtocol
{
    internal static bool IdleMaintenance()=>!BetaTransactionMaintenance.Active(BetaTransactionMaintenance.Marker)&&
        !BetaTransactionMaintenance.Active(BetaTransactionMaintenance.MachineInstallerMarker)&&
        !BetaTransactionMaintenance.Active(@"Global\SquadDock.Windows.Maintenance")&&
        !BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Maintenance");
    internal static byte[] Challenge(BetaPipeCorrelation correlation,ProtectedBetaJournalAnchor anchor,string manifestSha256)
    {
        if(!correlation.IsEnrollment||!QaLifecycleClosure.IsDigest(manifestSha256))throw new InvalidDataException("Invalid QA removal correlation.");
        // Separate magic-bound challenge from all regular enrollment/repair operations.
        return SHA256.HashData([.."QRM2"u8,..correlation.ChallengeCopy(),..Convert.FromHexString(anchor.HeadSha256),..Convert.FromHexString(manifestSha256)]);
    }
    internal static Task Write(PipeStream pipe,byte[] challenge,BetaEnrollmentFrame frame,CancellationToken ct)=>WriteCore(pipe,challenge,frame,ct);
    private static async Task WriteCore(PipeStream pipe,byte[] challenge,BetaEnrollmentFrame frame,CancellationToken ct)
    {
        byte[] data=BetaEnrollmentIntentCodec.Encode(challenge,frame);"QRM2"u8.CopyTo(data);
        await pipe.WriteAsync(data,ct).ConfigureAwait(false);await pipe.FlushAsync(ct).ConfigureAwait(false);
    }
    internal static async Task<BetaEnrollmentFrame> Read(PipeStream pipe,byte[] challenge,CancellationToken ct)
    {
        byte[] data=new byte[BetaEnrollmentIntentCodec.FrameBytes];await pipe.ReadExactlyAsync(data,ct).ConfigureAwait(false);
        if(!data.AsSpan(0,4).SequenceEqual("QRM2"u8))throw new InvalidDataException("Unexpected QA removal frame.");
        "SEN2"u8.CopyTo(data);return BetaEnrollmentIntentCodec.Decode(data,challenge);
    }
    internal static bool Confirm(string message,string title)=>MessageBoxW(IntPtr.Zero,message,title,0x00000124)==6;
    internal static void Notice(string message)=>_=MessageBoxW(IntPtr.Zero,message,"Squadock disposable cleanup QA",0x00000040);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern int MessageBoxW(IntPtr owner,string message,string title,uint flags);
}
