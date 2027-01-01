// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Models;
using Xunit;

namespace SquadDock.Core.Tests.Models;

public class AppTabTests
{
    [Fact]
    public void All_HasExactlyTheFourTabsFromPullRequest22_InOrder()
    {
        Assert.Equal(
            new[] { AppTab.Party, AppTab.Conversation, AppTab.VoiceAndDevices, AppTab.Friends },
            AppTabs.All.Select(t => t.Tab));
    }

    [Fact]
    public void All_HasTheExactTitlesFromPcpspartyGui()
    {
        Assert.Equal(
            new[] { "Party", "Conversation", "Voice & Devices", "Friends" },
            AppTabs.All.Select(t => t.Title));
    }

    [Fact]
    public void MainShellState_Initial_StartsOfflineAndUnsignedIn()
    {
        MainShellState state = MainShellState.Initial;
        Assert.Equal(AppTab.Party, state.SelectedTab);
        Assert.False(state.IsBridgeAvailable);
        Assert.False(state.IsSignedIn);
        Assert.False(state.PartyAvailable);
        Assert.Empty(state.PartyMembers);
        Assert.Empty(state.Friends);
        Assert.Empty(state.Conversation);
        Assert.Single(state.MicDevices);
        Assert.Single(state.SpeakerDevices);
        Assert.Equal("no bridge", state.StatusMessage);
    }
}
