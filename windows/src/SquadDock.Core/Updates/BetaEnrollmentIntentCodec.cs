// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
namespace SquadDock.Core.Updates;
public enum BetaEnrollmentFrame:byte { Confirm=1,Accepted=2,Rejected=3,FinalReceipt=4,Abort=5 }
public static class BetaEnrollmentIntentCodec
{
    public const int FrameBytes=4+BetaUpdateTransfer.ChallengeBytes+1;
    public static byte[] KeyBoundChallenge(BetaPipeCorrelation correlation,ReadOnlySpan<byte> independentlyCompiledPin)
    {if(!correlation.IsEnrollment||independentlyCompiledPin.Length is <1 or >2048)throw new InvalidDataException("Invalid enrollment correlation/key.");return SHA256.HashData([.."SEN2"u8,..correlation.ChallengeCopy(),..SHA256.HashData(independentlyCompiledPin)]);}
    public static byte[] Encode(ReadOnlySpan<byte> challenge,BetaEnrollmentFrame frame)
    {if(challenge.Length!=BetaUpdateTransfer.ChallengeBytes||challenge.IndexOfAnyExcept((byte)0)<0||!Enum.IsDefined(frame))throw new InvalidDataException("Invalid enrollment frame.");byte[] result=new byte[FrameBytes];"SEN2"u8.CopyTo(result);challenge.CopyTo(result.AsSpan(4));result[^1]=(byte)frame;return result;}
    public static BetaEnrollmentFrame Decode(ReadOnlySpan<byte> bytes,ReadOnlySpan<byte> challenge)
    {if(bytes.Length!=FrameBytes||challenge.Length!=BetaUpdateTransfer.ChallengeBytes||challenge.IndexOfAnyExcept((byte)0)<0||!bytes[..4].SequenceEqual("SEN2"u8)||!CryptographicOperations.FixedTimeEquals(bytes.Slice(4,BetaUpdateTransfer.ChallengeBytes),challenge)||!Enum.IsDefined((BetaEnrollmentFrame)bytes[^1]))throw new InvalidDataException("Invalid enrollment frame.");return (BetaEnrollmentFrame)bytes[^1];}
}
