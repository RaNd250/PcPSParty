// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Models;
using Xunit;
namespace SquadDock.Core.Tests.Models;
public sealed class ControllerEdgeTests
{
    [Fact] public void OnlyNewPressWhileEnabledInLivePartyTriggers()
    {
        var edge = new ControllerEdge();
        Assert.False(edge.Update(true, false, true));
        Assert.False(edge.Update(true, true, true));
        Assert.False(edge.Update(false, true, true));
        Assert.True(edge.Update(true, true, true));
        Assert.False(edge.Update(true, true, true));
        Assert.False(edge.Update(false, true, true));
        Assert.False(edge.Update(true, true, false));
        Assert.False(edge.Update(true, true, true));
    }
}
