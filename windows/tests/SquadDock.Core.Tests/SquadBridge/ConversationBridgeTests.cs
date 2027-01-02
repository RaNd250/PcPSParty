// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Models;
using SquadDock.Core.SquadBridge;
using Xunit;

namespace SquadDock.Core.Tests.SquadBridge;

public sealed class ConversationBridgeTests
{
    private static readonly ConversationKey Key=new("group-test","thread-test");
    private sealed class Native : FakeSquadBridgeNativeApi,IConversationNativeApi
    {
        public bool HasMessagingExports { get; set; }=true;
        public int Sends;
        public int Cancels;
        public ManualResetEventSlim Entered=new(false);
        public ManualResetEventSlim Release=new(false);
        public bool Block;
        public int ListConversations(IntPtr h,out IntPtr json,out IntPtr error)
            => Produce(("""[{"group_id":"group-test","thread_id":"thread-test","group":false,"members":[]}]""",0,null),out json,out error);
        public int ReadThread(IntPtr h,string group,string thread,string before,out IntPtr json,out IntPtr error)
        {
            if (Block)
            {
                Entered.Set();
                Release.Wait(TimeSpan.FromSeconds(10));
            }
            return Produce(("""{"messages":[],"complete":true}""",0,null),out json,out error);
        }
        public int SendText(IntPtr h,string group,string thread,string text,out IntPtr json,out IntPtr error)
        {
            Sends++;
            return Produce(("""{"id":"sent-test","kind":"text","text":"confirmed","sender":"test","from_user":true}""",0,null),out json,out error);
        }
        public void CancelMessaging(IntPtr h) { Interlocked.Increment(ref Cancels); Release.Set(); }
    }

    [Fact]
    public async Task LegacyNativeRetainsVoiceButCannotMessage()
    {
        var native=new FakeSquadBridgeNativeApi { IsSignedInImpl=_=>1 };
        using var c=SquadBridgeClient.TryOpen(null,null,native).Client!;
        Assert.False(c.IsMessagingAvailable);
        var result=await c.ListConversationsAsync(c.ConversationSession,CancellationToken.None);
        Assert.Equal(ConversationError.Unavailable,result.Error);
        Assert.Equal(SquadBridgeError.Ok,c.SendMicrophone(new short[960]));
    }

    [Fact]
    public async Task ListingScopesExactThreadThenLogoutInvalidatesIt()
    {
        var native=new Native { IsSignedInImpl=_=>1 };
        using var c=SquadBridgeClient.TryOpen(null,null,native).Client!;
        long session=c.ConversationSession;
        Assert.True(c.IsMessagingAvailable);
        Assert.Equal(ConversationError.Invalid,(await c.SendTextAsync(session,Key,"x",default)).Error);
        Assert.True((await c.ListConversationsAsync(session,default)).Success);
        Assert.Equal(ConversationError.Invalid,(await c.SendTextAsync(session,new("party","guessed"),"x",default)).Error);
        Assert.True((await c.SendTextAsync(session,Key,"x",default)).Success);
        Assert.Equal(1,native.Sends);
        Assert.Equal(2,native.FreeStringCallCount);
        c.SignOut();
        Assert.Equal(ConversationError.SessionChanged,(await c.SendTextAsync(session,Key,"x",default)).Error);
        Assert.Equal(1,native.Sends);
    }
    [Fact]
    public async Task CancellationWhileReadingDoesNotHoldVoiceGateOrCloseHandleEarly()
    {
        var native=new Native { IsSignedInImpl=_=>1, Block=true };
        using var c=SquadBridgeClient.TryOpen(null,null,native).Client!;
        using var token=new CancellationTokenSource();
        long session=c.ConversationSession;
        Assert.True((await c.ListConversationsAsync(session,default)).Success);
        var reading=c.ReadThreadAsync(session,Key,"",token.Token);
        try
        {
            // Dedicated hosted Windows jobs can be CPU-constrained by RSA fixture tests.
            // Native read remains blocked until finally, so these bounds still detect
            // a held voice gate or cancellation deadlock, not scheduler latency.
            Assert.True(native.Entered.Wait(TimeSpan.FromSeconds(15)));
            var audio=Task.Run(()=>c.SendMicrophone(new short[960]));
            Assert.Equal(SquadBridgeError.Ok, await audio.WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.Equal(0,native.CloseCallCount);
            token.Cancel();
            Assert.Equal(ConversationError.Cancelled,(await reading.WaitAsync(TimeSpan.FromSeconds(15))).Error);
            Assert.Equal(1,native.Cancels);
        }
        finally { native.Release.Set(); }
        c.Dispose();
        Assert.Equal(1,native.CloseCallCount);
    }
}
