// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Audio;
using Xunit;
namespace SquadDock.Core.Tests.Audio;
public class PartyPlaybackPolicyTests
{
    private readonly DateTimeOffset _now = DateTimeOffset.UnixEpoch;
    [Fact] public void ExistingLivePartyDoesNotStartUnrequestedPlayback()
    { var p = new PartyPlaybackPolicy(); Assert.False(p.TryConsume(_now,true,true,false)); }
    [Fact] public void ExplicitRequestWaitsForLiveAndOnlyConsumesOnce()
    {
        var p = new PartyPlaybackPolicy(); p.Request(_now);
        Assert.False(p.TryConsume(_now,true,false,false));
        Assert.True(p.TryConsume(_now.AddSeconds(3),true,true,false));
        Assert.False(p.TryConsume(_now.AddSeconds(4),true,true,false));
    }
    [Fact] public void DisconnectOrTerminalFailureCancels()
    {
        var p = new PartyPlaybackPolicy(); p.Request(_now);
        Assert.False(p.TryConsume(_now,false,false,false));
        Assert.False(p.TryConsume(_now,true,true,false));
        p.Request(_now); Assert.False(p.TryConsume(_now,true,false,true)); Assert.False(p.TryConsume(_now,true,true,false));
    }
    [Fact] public void ExpiryAndExplicitCancelPreventLateAutoPlayback()
    {
        var p = new PartyPlaybackPolicy(); p.Request(_now);
        Assert.False(p.TryConsume(_now.AddSeconds(60),true,true,false));
        p.Request(_now); p.Cancel(); Assert.False(p.TryConsume(_now,true,true,false));
    }
}
