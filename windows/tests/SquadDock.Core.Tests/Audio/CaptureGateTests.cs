// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Audio;
using SquadDock.Core.SquadBridge;
using SquadDock.Core.Tests.SquadBridge;
using Xunit;
namespace SquadDock.Core.Tests.Audio;
public sealed class CaptureGateTests
{
    [Fact] public void NothingSentUntilExplicitStartAndLive()
    {
        var bridge = new FakeSquadBridge(); var gate = new CaptureGate(bridge);
        Assert.False(gate.Start()); gate.Feed(new byte[1920]); gate.SetLive(true); gate.Feed(new byte[1920]);
        Assert.Equal(0, bridge.FramesSent); Assert.True(gate.Start());
        gate.Feed(new byte[1000]); Assert.Equal(0, bridge.FramesSent);
        gate.Feed(new byte[920]); Assert.Equal(1, bridge.FramesSent); Assert.Equal(960, bridge.LastFrameSize);
        gate.Stop(); gate.Feed(new byte[1920]); Assert.Equal(1, bridge.FramesSent);
    }
    [Fact] public void DisconnectClearsPartialFrameAndNeverAutoRestarts()
    {
        var bridge = new FakeSquadBridge(); var gate = new CaptureGate(bridge); gate.SetLive(true); gate.Start();
        gate.Feed(new byte[1000]); gate.SetLive(false); gate.Feed(new byte[1920]);
        gate.SetLive(true); gate.Feed(new byte[1920]); Assert.Equal(0, bridge.FramesSent);
        gate.Start(); gate.Feed(new byte[920]); Assert.Equal(0, bridge.FramesSent);
    }
    [Fact] public void ExplicitSilenceOnlyInsideActiveCapture()
    {
        var bridge = new FakeSquadBridge(); var gate = new CaptureGate(bridge);
        gate.SendSilence(); gate.SetLive(true); gate.SendSilence(); Assert.Equal(0, bridge.FramesSent);
        gate.Start(); gate.SendSilence(); Assert.Equal(1, bridge.FramesSent); Assert.Equal(960, bridge.LastFrameSize);
        gate.Stop(); gate.SendSilence(); Assert.Equal(1, bridge.FramesSent);
    }
    [Fact] public void NativeSendErrorStopsGate()
    {
        var bridge = new FakeSquadBridge { SendResult = SquadBridgeError.MicDisabled }; var gate = new CaptureGate(bridge);
        gate.SetLive(true); gate.Start(); gate.Feed(new byte[1920]); Assert.False(gate.Active);
        gate.Feed(new byte[1920]); Assert.Equal(1, bridge.FramesSent);
    }
}
