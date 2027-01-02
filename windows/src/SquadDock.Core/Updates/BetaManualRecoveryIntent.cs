// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;

namespace SquadDock.Core.Updates;

public enum BetaRecoveryFrame : byte
{
    ConfirmExactPrevious=1, Accepted=2, Rejected=3, FinalReceipt=4, Abort=5
}

/// <summary>Separate bounded manual recovery protocol; fixed frames carry no
/// transaction, path, package, version, credential or command. The random
/// challenge correlates an already authenticated local channel, not authority.</summary>
public static class BetaRecoveryIntentCodec
{
    public const int FrameBytes=4+BetaUpdateTransfer.ChallengeBytes+1;
    // Both endpoints independently read the protected anchor/full journal.
    // Bind that exact head into the frame challenge without transmitting it.
    public static byte[] HeadBoundChallenge(BetaPipeCorrelation correlation,string protectedHeadSha256)
    {
        if(!correlation.IsManualRepair || protectedHeadSha256 is null || protectedHeadSha256.Length!=64 ||
            protectedHeadSha256.Any(c=>c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new InvalidDataException("Invalid manual repair head correlation.");
        byte[] nonce=correlation.ChallengeCopy(),head=Convert.FromHexString(protectedHeadSha256);
        return SHA256.HashData([.."Squadock.ManualRecovery.v2"u8,..nonce,..head]);
    }
    public static byte[] Encode(ReadOnlySpan<byte> challenge,BetaRecoveryFrame kind)
    {
        if(challenge.Length!=BetaUpdateTransfer.ChallengeBytes || challenge.IndexOfAnyExcept((byte)0)<0 || !Enum.IsDefined(kind))
            throw new InvalidDataException("Invalid manual recovery correlation or frame.");
        byte[] frame=new byte[FrameBytes];
        "SRM2"u8.CopyTo(frame); challenge.CopyTo(frame.AsSpan(4)); frame[^1]=(byte)kind;
        return frame;
    }
    public static BetaRecoveryFrame Decode(ReadOnlySpan<byte> frame,ReadOnlySpan<byte> challenge)
    {
        if(frame.Length!=FrameBytes || challenge.Length!=BetaUpdateTransfer.ChallengeBytes || challenge.IndexOfAnyExcept((byte)0)<0 ||
            !frame[..4].SequenceEqual("SRM2"u8) || !CryptographicOperations.FixedTimeEquals(frame.Slice(4,BetaUpdateTransfer.ChallengeBytes),challenge) ||
            !Enum.IsDefined((BetaRecoveryFrame)frame[^1]))
            throw new InvalidDataException("Invalid manual recovery frame.");
        return (BetaRecoveryFrame)frame[^1];
    }
}

/// <summary>Trusted local observations only, never populated from IPC claims.
/// A future repair client/helper adapter must independently hold and validate
/// actual process objects, same SID/session, exact protected repair image and
/// enrolled elevated helper, UAC, and the explicit confirmation interaction.
/// The current app may be broken, so update's normal app proof is not a
/// substitute for a separately protected repair client.</summary>
public sealed record BetaRecoveryOwnerObservation(string OwnerSid,uint RepairProcessId,uint SessionId,
    bool HeldExactProtectedRepairClientVerified,bool HeldSameNormalUserVerified,bool FreshInteractiveConfirmationVerified,
    bool ExplicitFreshUacVerified,bool ExactEnrolledElevatedHelperVerified);

/// <summary>Strict single-use manual intent ceremony. Pure protocol policy for
/// future trusted repair UI; no OS/IPC launch or user confirmation UI exists.
/// Bound to exact protected pending head before confirmation; all positive
/// transitions require fresh independently derived owner evidence.</summary>
public sealed class BetaManualRecoveryIntent
{
    private enum Phase { AwaitConfirmation,AwaitReceipt,AwaitExit,Aborted,Consumed }
    private readonly BetaJournalReadResult _head;
    private readonly TimeProvider _clock;
    private readonly long _started;
    private Phase _phase;
    private uint _pid,_session;
    private int _minted;
    public BetaManualRecoveryIntent(BetaJournalReadResult exactProtectedHead,TimeProvider? clock=null)
    {
        if(!Eligible(exactProtectedHead)) throw new InvalidOperationException("No eligible pending protected recovery.");
        _head=exactProtectedHead; _clock=clock??TimeProvider.System; _started=_clock.GetTimestamp();
    }
    private static bool Eligible(BetaJournalReadResult h)=>h.State.Transaction is { Id:var id,Phase:BetaJournalPhase.Installing or BetaJournalPhase.VerifiedInstalled } &&
        id!=Guid.Empty && BetaPipePeerPolicy.IsCanonicalUserSid(h.State.AuthorizedUserSid);
    private bool Fresh()=>_clock.GetElapsedTime(_started) is var elapsed && elapsed>=TimeSpan.Zero && elapsed<=TimeSpan.FromMinutes(2);
    private bool Allows(BetaJournalReadResult current,BetaRecoveryOwnerObservation o)=>
        Fresh() && current==_head && Eligible(current) && o.OwnerSid==current.State.AuthorizedUserSid &&
        o.RepairProcessId!=0 && o.SessionId!=0 && (_pid==0 || (_pid==o.RepairProcessId && _session==o.SessionId)) &&
        o.HeldExactProtectedRepairClientVerified && o.HeldSameNormalUserVerified && o.FreshInteractiveConfirmationVerified &&
        o.ExplicitFreshUacVerified && o.ExactEnrolledElevatedHelperVerified;

    public BetaRecoveryFrame Confirm(BetaRecoveryFrame frame,BetaJournalReadResult current,BetaRecoveryOwnerObservation observation)
    {
        if(_phase!=Phase.AwaitConfirmation || frame!=BetaRecoveryFrame.ConfirmExactPrevious || !Allows(current,observation))
        { Abort(); return BetaRecoveryFrame.Rejected; }
        _pid=observation.RepairProcessId; _session=observation.SessionId; _phase=Phase.AwaitReceipt;
        return BetaRecoveryFrame.Accepted;
    }
    public bool ReceiveFinalReceipt(BetaRecoveryFrame frame,BetaJournalReadResult current,BetaRecoveryOwnerObservation observation,bool affirmativeAckDelivered)
    {
        if(_phase!=Phase.AwaitReceipt || frame!=BetaRecoveryFrame.FinalReceipt || !affirmativeAckDelivered || !Allows(current,observation))
        { Abort(); return false; }
        _phase=Phase.AwaitExit; return true;
    }
    public void Abort() { if(_phase!=Phase.Consumed) _phase=Phase.Aborted; }
    public Consent? ObserveExit(BetaJournalReadResult current,BetaRecoveryOwnerObservation observation,
        bool cleanAuthenticatedChannelEof,bool actualHeldRepairPeerExitedNormally,bool independentAllSessionsStopped)
    {
        if(_phase!=Phase.AwaitExit || !Allows(current,observation) || !cleanAuthenticatedChannelEof ||
            !actualHeldRepairPeerExitedNormally || !independentAllSessionsStopped)
        { Abort(); return null; }
        _phase=Phase.Consumed;
        return Consent.Mint(this);
    }

    /// <summary>Single-use in-process capability, no usable public constructor.
    /// No generic confirmation boolean can invoke recovery. The orchestrator
    /// reads the actual protected head and derives the retained previous itself.</summary>
    public sealed class Consent
    {
        private readonly BetaJournalReadResult _head;
        private readonly TimeProvider _clock;
        private readonly long _accepted;
        private int _used;
        private Consent(BetaJournalReadResult head,TimeProvider clock)
        { _head=head; _clock=clock; _accepted=clock.GetTimestamp(); }
        internal static Consent Mint(BetaManualRecoveryIntent ceremony)
        {
            if(ceremony._phase!=Phase.Consumed || Interlocked.Exchange(ref ceremony._minted,1)!=0)
                throw new InvalidOperationException("Manual recovery intent was not accepted or already minted.");
            return new Consent(ceremony._head,ceremony._clock);
        }
        internal Guid TransactionId=>_head.State.Transaction!.Id;
        internal bool Consume(BetaJournalReadResult actual)
        {
            if(Interlocked.Exchange(ref _used,1)!=0) return false;
            TimeSpan elapsed=_clock.GetElapsedTime(_accepted);
            return elapsed>=TimeSpan.Zero && elapsed<=TimeSpan.FromSeconds(30) && actual==_head && Eligible(actual);
        }
    }
}
