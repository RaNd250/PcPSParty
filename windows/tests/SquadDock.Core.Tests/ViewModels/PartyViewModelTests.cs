// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.SquadBridge;
using SquadDock.Core.Tests.SquadBridge;
using SquadDock.Core.ViewModels;
using Xunit;

namespace SquadDock.Core.Tests.ViewModels;

public class PartyViewModelTests
{
    [Fact]
    public void Constructor_NullBridge_IsUnavailable()
    {
        var vm = new PartyViewModel(bridge: null);

        Assert.False(vm.IsBridgeAvailable);
        Assert.False(vm.PartyAvailable);
        Assert.False(vm.InParty);
        Assert.Empty(vm.Members);
        Assert.Contains("unavailable", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Constructor_BridgeAvailable_ReadsPartyAvailable()
    {
        var bridge = new FakeSquadBridge { PartyIsAvailable = true };
        var vm = new PartyViewModel(bridge);

        Assert.True(vm.IsBridgeAvailable);
        Assert.True(vm.PartyAvailable);
    }

    [Fact]
    public async Task JoinAsync_NullBridge_SetsUnavailableStatus_NeverThrows()
    {
        var vm = new PartyViewModel(bridge: null);
        await vm.JoinAsync("12345", bridgeOnly: true);
        Assert.Contains("unavailable", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task JoinAsync_Success_PassesArgumentsAndReportsSuccess()
    {
        var bridge = new FakeSquadBridge { JoinResult = SquadBridgeError.Ok };
        var vm = new PartyViewModel(bridge);

        await vm.JoinAsync("98765", bridgeOnly: false);

        Assert.Equal("98765", bridge.LastJoinedPartyId);
        Assert.Equal(false, bridge.LastJoinBridgeOnly);
        Assert.Contains("succeeded", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task JoinAsync_Failure_ReportsTheMappedErrorText()
    {
        var bridge = new FakeSquadBridge { JoinResult = SquadBridgeError.JoinRefused };
        var vm = new PartyViewModel(bridge);

        await vm.JoinAsync("1", bridgeOnly: true);

        Assert.Contains("join refused", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LeaveAsync_Success_ReportsSuccess()
    {
        var bridge = new FakeSquadBridge { LeaveResult = SquadBridgeError.Ok };
        var vm = new PartyViewModel(bridge);

        await vm.LeaveAsync();

        Assert.Contains("succeeded", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EnableMicrophoneAsync_And_MuteAsync_ReportOutcome()
    {
        var bridge = new FakeSquadBridge { EnableMicrophoneResult = SquadBridgeError.Ok, MuteResult = SquadBridgeError.MicDisabled };
        var vm = new PartyViewModel(bridge);

        await vm.EnableMicrophoneAsync();
        Assert.Contains("succeeded", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);

        await vm.MuteAsync();
        Assert.Contains("microphone not enabled", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateParty_UsesExistingBridgeAndShowsTransitionBeforeId()
    {
        var bridge = new FakeSquadBridge(); var vm = new PartyViewModel(bridge);
        await vm.CreateAsync(); Assert.Equal(1, bridge.StartPartyCount);
        vm.ApplyStatusJson("{\"party\":{\"stage\":\"joining\"}}"); Assert.True(vm.InParty); Assert.False(vm.IsLive);
    }

    [Fact]
    public void ApplyStatusJson_ConfirmedLiveParty_DoesNotShowStaleNoPartyMessage()
    {
        var vm = new PartyViewModel(new FakeSquadBridge());
        vm.ApplyStatusJson("""{"signed_in":true,"microphone_enabled":false,"party":{"stage":"live","party_id":"123456","microphone_muted":true,"problem":null,"members":[]}}""");
        Assert.True(vm.InParty);
        Assert.Equal("123456", vm.PartyId);
        Assert.Equal("Party voice connected.", vm.StateSummary);
        Assert.Empty(vm.StatusMessage);
    }

    [Fact]
    public void ApplyStatusJson_NoParty_ClearsPartyState()
    {
        var bridge = new FakeSquadBridge();
        var vm = new PartyViewModel(bridge);

        vm.ApplyStatusJson("{\"signed_in\":true,\"microphone_enabled\":true,\"party\":null}");

        Assert.True(vm.IsMicrophoneEnabled);
        Assert.Null(vm.PartyId);
        Assert.False(vm.InParty);
        Assert.Empty(vm.Members);
    }

    [Fact]
    public void ApplyStatusJson_WithParty_ParsesMembersAndFlags()
    {
        var bridge = new FakeSquadBridge();
        var vm = new PartyViewModel(bridge);
        const string json = """
        {
          "signed_in": true,
          "microphone_enabled": true,
          "party": {
            "stage": "live",
            "party_id": "555",
            "microphone_muted": true,
            "problem": null,
            "members": [
              {"account_id":"1","online_id":"me","you":true,"talking":false,"muted":false},
              {"account_id":"2","online_id":"friend","you":false,"talking":true,"muted":true}
            ]
          }
        }
        """;

        vm.ApplyStatusJson(json);

        Assert.Equal("555", vm.PartyId);
        Assert.True(vm.InParty);
        Assert.True(vm.IsMicrophoneMuted);
        Assert.Null(vm.Problem);
        Assert.Equal(2, vm.Members.Count);
        Assert.Equal("me", vm.Members[0].OnlineId);
        Assert.True(vm.Members[0].IsYou);
        Assert.True(vm.Members[1].IsMuted);
        Assert.True(vm.Members[1].IsTalking);
        Assert.True(vm.IsLive);
    }

    [Fact]
    public void ApplyStatusJson_PartyWithProblem_SurfacesProblemText()
    {
        var bridge = new FakeSquadBridge();
        var vm = new PartyViewModel(bridge);

        vm.ApplyStatusJson("{\"party\":{\"stage\":\"live\",\"party_id\":\"1\",\"microphone_muted\":false,\"problem\":\"network\",\"members\":[]}}");

        Assert.Equal("network", vm.Problem);
    }

    [Fact]
    public void ApplyStatusJson_MemberMissingAccountId_IsSkippedNotThrown()
    {
        var bridge = new FakeSquadBridge();
        var vm = new PartyViewModel(bridge);

        vm.ApplyStatusJson("{\"party\":{\"stage\":\"live\",\"party_id\":\"1\",\"microphone_muted\":false,\"problem\":null,\"members\":[{\"online_id\":\"no-id\"}]}}");

        Assert.Empty(vm.Members);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("[]")]
    public void ApplyStatusJson_MalformedPayload_DoesNotThrow(string? malformed)
    {
        var bridge = new FakeSquadBridge();
        var vm = new PartyViewModel(bridge);

        vm.ApplyStatusJson(malformed);

        Assert.False(vm.InParty);
    }
}
