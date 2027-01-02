// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Pipes;
using SquadDock.Core.Updates;
namespace SquadDock.Windows.Desktop;
internal static class BetaConsentPipeFrames
{
    internal static async Task WriteAsync(PipeStream pipe,byte[] challenge,BetaConsentFrame kind,CancellationToken ct){await pipe.WriteAsync(BetaConsentIntentCodec.Encode(challenge,kind),ct).ConfigureAwait(false);await pipe.FlushAsync(ct).ConfigureAwait(false);}
    internal static async Task<BetaConsentFrame> ReadAsync(PipeStream pipe,byte[] challenge,CancellationToken ct){byte[] frame=new byte[BetaConsentIntentCodec.FrameBytes];await pipe.ReadExactlyAsync(frame,ct).ConfigureAwait(false);return BetaConsentIntentCodec.Decode(frame,challenge);}
}
