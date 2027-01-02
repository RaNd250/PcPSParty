// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class BetaPipeLeaseControlTests
{
    private static readonly BetaLeaseRequest Wait=new(1,BetaLeaseCommand.WaitForVoluntaryExit), Commit=new(2,BetaLeaseCommand.CommitExitIntent), Receipt=new(3,BetaLeaseCommand.ConfirmExitIntentReceipt);
    [Fact]
    public async Task CorrelatedFramesHaveFixedBoundsAndDirectionAndMatchExpectedRequest()
    {
        byte[] nonce=BetaPipeCorrelation.Create(101).ChallengeCopy();
        using var stream=new MemoryStream();
        await BetaPipeLeaseControl.WriteRequestAsync(stream,nonce,Wait); await BetaPipeLeaseControl.WriteRequestAsync(stream,nonce,Commit);
        Assert.Equal(76,stream.Length); stream.Position=0;
        Assert.Equal(Wait,await BetaPipeLeaseControl.ReadRequestOrEofAsync(stream,nonce));
        Assert.Equal(Commit,await BetaPipeLeaseControl.ReadRequestOrEofAsync(stream,nonce));
        Assert.Null(await BetaPipeLeaseControl.ReadRequestOrEofAsync(stream,nonce));
        byte[] request=stream.ToArray()[..38], wrong=nonce.ToArray(); wrong[0]^=1;
        await Assert.ThrowsAsync<InvalidDataException>(()=>BetaPipeLeaseControl.ReadRequestOrEofAsync(new MemoryStream(request),wrong));
        await Assert.ThrowsAsync<EndOfStreamException>(()=>BetaPipeLeaseControl.ReadRequestOrEofAsync(new MemoryStream(request[..^1]),nonce));
        request[^1]=255; await Assert.ThrowsAsync<InvalidDataException>(()=>BetaPipeLeaseControl.ReadRequestOrEofAsync(new MemoryStream(request),nonce));
        using var response=new MemoryStream(); var ack=new BetaLeaseResponse(Wait,BetaLeaseReply.WaitAccepted);
        await BetaPipeLeaseControl.WriteResponseAsync(response,nonce,ack); Assert.Equal(39,response.Length); response.Position=0;
        Assert.Equal(ack,await BetaPipeLeaseControl.ReadResponseAsync(response,nonce,Wait));
        byte[] bytes=response.ToArray();
        await Assert.ThrowsAsync<InvalidDataException>(()=>BetaPipeLeaseControl.ReadResponseAsync(new MemoryStream(bytes),nonce,Commit));
        await Assert.ThrowsAsync<InvalidDataException>(()=>BetaPipeLeaseControl.ReadRequestOrEofAsync(new MemoryStream(bytes),nonce));
        bytes[^1]=(byte)BetaLeaseReply.ExitIntentAccepted;
        await Assert.ThrowsAsync<InvalidDataException>(()=>BetaPipeLeaseControl.ReadResponseAsync(new MemoryStream(bytes),nonce,Wait));
        await Assert.ThrowsAsync<InvalidDataException>(()=>BetaPipeLeaseControl.WriteRequestAsync(new MemoryStream(),nonce,new(0,BetaLeaseCommand.Abort)));
        await Assert.ThrowsAsync<InvalidDataException>(()=>BetaPipeLeaseControl.WriteRequestAsync(new MemoryStream(),nonce,new(5,BetaLeaseCommand.Abort)));
        await Assert.ThrowsAsync<InvalidDataException>(()=>BetaPipeLeaseControl.WriteResponseAsync(new MemoryStream(),nonce,new(Commit,BetaLeaseReply.WaitAccepted)));
    }
    [Fact]
    public void WaitAndFinalIntentRequireSeparateAffirmativeIndependentReverification()
    {
        var state=new BetaLeaseControlState(); Assert.True(state.CanAccept(Wait)); Assert.False(state.CanAccept(Commit));
        Assert.Equal(BetaLeaseReply.WaitAccepted,state.Apply(Wait,true).Reply); Assert.Equal(BetaLeasePhase.WaitAccepted,state.Phase);
        Assert.Equal(BetaLeaseReply.ExitIntentAccepted,state.Apply(Commit,true).Reply); Assert.Equal(BetaLeasePhase.ExitIntentAccepted,state.Phase);
        Assert.True(state.ConfirmReceipt(Receipt,true)); Assert.Equal(BetaLeasePhase.ExitIntentConfirmed,state.Phase);
        Assert.True(state.ObserveExit(true,true,true,true)); Assert.Equal(BetaLeasePhase.ExitObservedAndReverified,state.Phase);
        foreach(bool first in new[]{true,false})
        {
            state=new(); if(!first) { Assert.Equal(BetaLeaseReply.Rejected,state.Apply(Wait,false).Reply); }
            else { state.Apply(Wait,true); Assert.Equal(BetaLeaseReply.Rejected,state.Apply(Commit,false).Reply); }
            Assert.False(state.ObserveExit(true,true,true,true)); Assert.True(state.Terminal);
        }
    }
    [Fact]
    public void DisconnectOrExitBeforeExplicitFinalIntentAlwaysAborts()
    {
        for(int phase=0;phase<=2;phase++)
        {
            var state=new BetaLeaseControlState(); if(phase>=1) state.Apply(Wait,true); if(phase>=2) state.Apply(Commit,true);
            Assert.False(state.ObserveExit(true,true,true,true)); Assert.Equal(BetaLeasePhase.Aborted,state.Phase);
        }
    }
    [Fact]
    public void FinalIntentAloneNeverAllowsInstallationOrUnconfirmedExit()
    {
        for(int i=0;i<4;i++)
        {
            var state=new BetaLeaseControlState(); state.Apply(Wait,true); state.Apply(Commit,true); state.ConfirmReceipt(Receipt,true);
            Assert.False(state.ObserveExit(i!=0,i!=1,i!=2,i!=3)); Assert.Equal(BetaLeasePhase.Aborted,state.Phase);
        }
    }
    [Fact]
    public void AbortIsAcceptedBeforeWaitAfterWaitOrAfterFinalIntentBeforeExit()
    {
        for(byte seq=1;seq<=4;seq++)
        {
            var state=new BetaLeaseControlState(); if(seq>=2) state.Apply(Wait,true); if(seq>=3) state.Apply(Commit,true); if(seq>=4) state.ConfirmReceipt(Receipt,true);
            Assert.Equal(BetaLeaseReply.Aborted,state.Apply(new(seq,BetaLeaseCommand.Abort),false).Reply);
            Assert.Equal(BetaLeasePhase.Aborted,state.Phase); Assert.False(state.ObserveExit(true,true,true,true));
        }
    }
    [Fact]
    public void DuplicateOutOfOrderOrUnexpectedCommandsRejectAndAreTerminal()
    {
        foreach(var request in new[]{Wait,new BetaLeaseRequest(3,BetaLeaseCommand.CommitExitIntent),new BetaLeaseRequest(2,BetaLeaseCommand.WaitForVoluntaryExit)})
        {
            var state=new BetaLeaseControlState(); state.Apply(Wait,true);
            Assert.False(state.CanAccept(request)); Assert.Equal(BetaLeaseReply.Rejected,state.Apply(request,true).Reply);
            Assert.Equal(BetaLeasePhase.Rejected,state.Phase); Assert.False(state.ObserveExit(true,true,true,true));
        }
        var direct=new BetaLeaseControlState(); Assert.Equal(BetaLeaseReply.Rejected,direct.Apply(Commit,true).Reply); Assert.True(direct.Terminal);
    }
    [Fact]
    public void NormalReceiptCannotBeReplayedOrAcceptedWithoutIndependentVerification()
    {
        var state=new BetaLeaseControlState(); state.Apply(Wait,true); state.Apply(Commit,true);
        Assert.False(state.ConfirmReceipt(Receipt,false)); Assert.Equal(BetaLeasePhase.Rejected,state.Phase);
        state=new(); state.Apply(Wait,true); state.Apply(Commit,true); Assert.True(state.ConfirmReceipt(Receipt,true));
        Assert.False(state.ConfirmReceipt(Receipt,true)); Assert.Equal(BetaLeasePhase.Rejected,state.Phase);
    }

}
