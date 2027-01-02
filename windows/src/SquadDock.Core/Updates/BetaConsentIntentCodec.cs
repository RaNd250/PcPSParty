// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;

namespace SquadDock.Core.Updates;

public enum BetaConsentFrame:byte { Enable=1,Disable=2,Accepted=3,Rejected=4,FinalReceipt=5,Committed=6,Abort=7 }
public enum BetaConsentOutcome { Committed,AlreadySet,Denied,Unavailable,Failed }

/// <summary>Separate compact, exact protected-head-bound consent protocol.
/// No transfer bytes, package path, key, version or install command.</summary>
public static class BetaConsentIntentCodec
{
    public const int FrameBytes=4+BetaUpdateTransfer.ChallengeBytes+1;
    public static byte[] HeadBoundChallenge(BetaPipeCorrelation correlation,string protectedHeadSha256)
    {
        if(!correlation.IsConsent||!JournalArtifact.IsDigest(protectedHeadSha256))throw new InvalidDataException("Invalid consent correlation/head.");
        return SHA256.HashData([.."SCM2"u8,..correlation.ChallengeCopy(),..Convert.FromHexString(protectedHeadSha256)]);
    }
    public static byte[] Encode(ReadOnlySpan<byte> challenge,BetaConsentFrame kind)
    {
        if(challenge.Length!=BetaUpdateTransfer.ChallengeBytes||challenge.IndexOfAnyExcept((byte)0)<0||!Enum.IsDefined(kind))throw new InvalidDataException("Invalid consent frame.");
        byte[] frame=new byte[FrameBytes];"SCM2"u8.CopyTo(frame);challenge.CopyTo(frame.AsSpan(4));frame[^1]=(byte)kind;return frame;
    }
    public static BetaConsentFrame Decode(ReadOnlySpan<byte> frame,ReadOnlySpan<byte> challenge)
    {
        if(frame.Length!=FrameBytes||challenge.Length!=BetaUpdateTransfer.ChallengeBytes||challenge.IndexOfAnyExcept((byte)0)<0||!frame[..4].SequenceEqual("SCM2"u8)||!CryptographicOperations.FixedTimeEquals(frame.Slice(4,BetaUpdateTransfer.ChallengeBytes),challenge)||!Enum.IsDefined((BetaConsentFrame)frame[^1]))throw new InvalidDataException("Invalid consent frame.");
        return (BetaConsentFrame)frame[^1];
    }
}
