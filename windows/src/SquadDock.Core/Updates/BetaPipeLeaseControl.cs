// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;

namespace SquadDock.Core.Updates;

// Fixed local protocol, no arguments. These messages authorize only a bounded
// wait for voluntary exit, not execution or modification of an installation.
public enum BetaLeaseCommand : byte { WaitForVoluntaryExit=1, Abort=2, CommitExitIntent=3, ConfirmExitIntentReceipt=4 }
public enum BetaLeaseReply : byte { WaitAccepted=1, Aborted=2, Rejected=3, ExitIntentAccepted=4 }
public readonly record struct BetaLeaseRequest(byte Sequence, BetaLeaseCommand Command);
public readonly record struct BetaLeaseResponse(BetaLeaseRequest Request, BetaLeaseReply Reply);

/// <summary>Fixed, challenge-correlated, direction-specific control frames over
/// an already authenticated connection after independently verified staging.
/// No path, command line, credential, trust key, journal data or install result.</summary>
public static class BetaPipeLeaseControl
{
    public const byte MaxRequests=4;
    private const int RequestBytes=4+BetaUpdateTransfer.ChallengeBytes+2, ResponseBytes=RequestBytes+1;
    private static readonly byte[] RequestMagic="SDL2"u8.ToArray(), ResponseMagic="SLA2"u8.ToArray();
    public static bool ValidRequest(BetaLeaseRequest request) => request.Sequence is >=1 and <=MaxRequests && Enum.IsDefined(request.Command);
    public static bool ValidReply(BetaLeaseResponse response) => ValidRequest(response.Request) && response.Request.Command!=BetaLeaseCommand.ConfirmExitIntentReceipt && (response.Reply==BetaLeaseReply.Rejected || (response.Request.Command,response.Reply) switch
    {
        (BetaLeaseCommand.WaitForVoluntaryExit,BetaLeaseReply.WaitAccepted)=>true,
        (BetaLeaseCommand.Abort,BetaLeaseReply.Aborted)=>true,
        (BetaLeaseCommand.CommitExitIntent,BetaLeaseReply.ExitIntentAccepted)=>true,
        _=>false
    });
    private static byte[] Challenge(ReadOnlyMemory<byte> challenge)
    {
        if(challenge.Length!=BetaUpdateTransfer.ChallengeBytes || challenge.Span.IndexOfAnyExcept((byte)0)<0) throw new InvalidDataException("Invalid beta lease correlation.");
        return challenge.ToArray();
    }
    public static Task WriteRequestAsync(Stream stream,ReadOnlyMemory<byte> challenge,BetaLeaseRequest request,CancellationToken ct=default)
    {
        if(!ValidRequest(request)) throw new InvalidDataException("Invalid beta lease request.");
        return WriteAsync(stream,Challenge(challenge),request,null,ct);
    }
    public static Task WriteResponseAsync(Stream stream,ReadOnlyMemory<byte> challenge,BetaLeaseResponse response,CancellationToken ct=default)
    {
        if(!ValidReply(response)) throw new InvalidDataException("Invalid beta lease response.");
        return WriteAsync(stream,Challenge(challenge),response.Request,response.Reply,ct);
    }
    private static async Task WriteAsync(Stream stream,byte[] challenge,BetaLeaseRequest request,BetaLeaseReply? reply,CancellationToken ct)
    {
        if(!stream.CanWrite) throw new InvalidDataException("Beta lease stream not writable.");
        byte[] frame=new byte[reply.HasValue?ResponseBytes:RequestBytes];
        (reply.HasValue?ResponseMagic:RequestMagic).CopyTo(frame,0); challenge.CopyTo(frame,4);
        frame[RequestBytes-2]=request.Sequence; frame[RequestBytes-1]=(byte)request.Command;
        if(reply.HasValue) frame[^1]=(byte)reply.Value;
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct); lifetime.CancelAfter(TimeSpan.FromSeconds(15));
        await stream.WriteAsync(frame,lifetime.Token).ConfigureAwait(false); await stream.FlushAsync(lifetime.Token).ConfigureAwait(false);
    }
    /// <summary>Null only for clean EOF before any frame byte. Truncation,
    /// timeout, malformed frames and all other failures are not clean EOF.</summary>
    public static async Task<BetaLeaseRequest?> ReadRequestOrEofAsync(Stream stream,ReadOnlyMemory<byte> challenge,CancellationToken ct=default)
    {
        if(!stream.CanRead) throw new InvalidDataException("Beta lease stream not readable.");
        byte[] nonce=Challenge(challenge),frame=new byte[RequestBytes];
        // The helper supplies the overall bounded control/exit-window lifetime.
        // Waiting for the first byte is capped by that lifetime; once received,
        // a peer cannot keep a partial frame alive indefinitely.
        using var initial=CancellationTokenSource.CreateLinkedTokenSource(ct); initial.CancelAfter(TimeSpan.FromMinutes(2));
        if(await stream.ReadAsync(frame.AsMemory(0,1),initial.Token).ConfigureAwait(false)==0) return null;
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(initial.Token); lifetime.CancelAfter(TimeSpan.FromSeconds(15));
        await stream.ReadExactlyAsync(frame.AsMemory(1),lifetime.Token).ConfigureAwait(false);
        return ParseRequest(frame,nonce,RequestMagic);
    }
    public static async Task<BetaLeaseResponse> ReadResponseAsync(Stream stream,ReadOnlyMemory<byte> challenge,BetaLeaseRequest expected,CancellationToken ct=default)
    {
        if(!stream.CanRead || !ValidRequest(expected)) throw new InvalidDataException("Invalid expected beta lease response.");
        byte[] nonce=Challenge(challenge),frame=new byte[ResponseBytes];
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct); lifetime.CancelAfter(TimeSpan.FromSeconds(15));
        await stream.ReadExactlyAsync(frame,lifetime.Token).ConfigureAwait(false);
        var response=new BetaLeaseResponse(ParseRequest(frame,nonce,ResponseMagic),(BetaLeaseReply)frame[^1]);
        if(response.Request!=expected || !ValidReply(response)) throw new InvalidDataException("Unexpected beta lease acknowledgement.");
        return response;
    }
    private static BetaLeaseRequest ParseRequest(byte[] frame,byte[] nonce,byte[] magic)
    {
        var request=new BetaLeaseRequest(frame[RequestBytes-2],(BetaLeaseCommand)frame[RequestBytes-1]);
        if(!frame.AsSpan(0,4).SequenceEqual(magic) || !CryptographicOperations.FixedTimeEquals(frame.AsSpan(4,BetaUpdateTransfer.ChallengeBytes),nonce) || !ValidRequest(request))
            throw new InvalidDataException("Invalid beta lease control frame.");
        return request;
    }
}

public enum BetaLeasePhase { ProtectedReady, WaitAccepted, ExitIntentAccepted, ExitIntentConfirmed, Aborted, Rejected, ExitObservedAndReverified }

/// <summary>Pure single-helper-session state machine; a fresh independent local
/// proof is required for each affirmative response. No transition itself authorizes
/// install. A delivered final acknowledgement, correlated normal receipt, clean channel close, actual held
/// normal process exit and independent post-exit gates are separately required.</summary>
public sealed class BetaLeaseControlState
{
    private byte _sequence;
    public BetaLeasePhase Phase { get; private set; }=BetaLeasePhase.ProtectedReady;
    public bool Terminal=>Phase is BetaLeasePhase.Aborted or BetaLeasePhase.Rejected or BetaLeasePhase.ExitObservedAndReverified;
    public bool CanAccept(BetaLeaseRequest request) => !Terminal && BetaPipeLeaseControl.ValidRequest(request) && request.Sequence==_sequence+1 &&
        (request.Command==BetaLeaseCommand.Abort || (Phase,request.Command) is
        (BetaLeasePhase.ProtectedReady,BetaLeaseCommand.WaitForVoluntaryExit) or (BetaLeasePhase.WaitAccepted,BetaLeaseCommand.CommitExitIntent) or
        (BetaLeasePhase.ExitIntentAccepted,BetaLeaseCommand.ConfirmExitIntentReceipt));
    public BetaLeaseResponse Apply(BetaLeaseRequest request,bool independentlyReverified)
    {
        if(!CanAccept(request) || request.Command==BetaLeaseCommand.ConfirmExitIntentReceipt) { if(!Terminal) Phase=BetaLeasePhase.Rejected; return new(request,BetaLeaseReply.Rejected); }
        _sequence=request.Sequence;
        if(request.Command==BetaLeaseCommand.Abort) { Phase=BetaLeasePhase.Aborted; return new(request,BetaLeaseReply.Aborted); }
        if(!independentlyReverified) { Phase=BetaLeasePhase.Rejected; return new(request,BetaLeaseReply.Rejected); }
        if(request.Command==BetaLeaseCommand.WaitForVoluntaryExit) { Phase=BetaLeasePhase.WaitAccepted; return new(request,BetaLeaseReply.WaitAccepted); }
        Phase=BetaLeasePhase.ExitIntentAccepted; return new(request,BetaLeaseReply.ExitIntentAccepted);
    }
    // One-way receipt proves that the normal app read the final acceptance.
    // There is no receipt reply and no additional acknowledgement loop.
    public bool ConfirmReceipt(BetaLeaseRequest request,bool independentlyReverified)
    {
        if(!CanAccept(request) || request.Command!=BetaLeaseCommand.ConfirmExitIntentReceipt || !independentlyReverified)
        { if(!Terminal) Phase=BetaLeasePhase.Rejected; return false; }
        _sequence=request.Sequence; Phase=BetaLeasePhase.ExitIntentConfirmed; return true;
    }
    public void Abort() { if(!Terminal) Phase=BetaLeasePhase.Aborted; }
    public bool ObserveExit(bool finalReplyDelivered,bool cleanChannelClose,bool actualHeldProcessExitedNormally,bool independentlyReverifiedAfterExit)
    {
        if(Terminal) return false;
        bool verified=Phase==BetaLeasePhase.ExitIntentConfirmed && finalReplyDelivered && cleanChannelClose && actualHeldProcessExitedNormally && independentlyReverifiedAfterExit;
        Phase=verified?BetaLeasePhase.ExitObservedAndReverified:BetaLeasePhase.Aborted;
        return verified;
    }
}
