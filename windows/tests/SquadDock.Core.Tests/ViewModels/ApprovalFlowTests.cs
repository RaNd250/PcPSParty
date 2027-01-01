// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.SquadBridge;
using SquadDock.Core.Tests.SquadBridge;
using SquadDock.Core.ViewModels;
using Xunit;

namespace SquadDock.Core.Tests.ViewModels;

public sealed class ApprovalFlowTests
{
    [Fact]
    public async Task ExplicitStartPollCancelClearsSecretDisplay()
    {
        var bridge = new FakeSquadBridge();
        var vm = new AccountViewModel(bridge);
        Assert.Equal(0, bridge.QrStartCallCount);
        await vm.StartQrSignInAsync();
        Assert.True(vm.IsQrSignInActive);
        Assert.Equal(1, bridge.QrStartCallCount);
        bridge.QrResult = new("""{"active":true,"step":"awaiting_approval","user_code":"123456","approval_url":"https://sign-in.sony.com/example"}""", SquadBridgeError.Ok, null);
        await vm.PollQrStateAsync();
        Assert.True(vm.CanOpenQrApprovalUrl);
        Assert.Equal("123456", vm.QrUserCode);
        Assert.DoesNotContain("123456", vm.QrStatusMessage);
        Assert.DoesNotContain("https://", vm.QrStatusMessage);
        await vm.CancelQrSignInAsync();
        Assert.Equal(1, bridge.QrCancelCallCount);
        Assert.False(vm.IsQrSignInActive);
        Assert.Null(vm.QrUserCode); Assert.Null(vm.QrApprovalUrl);
        await vm.PollQrStateAsync(); Assert.Null(vm.QrApprovalUrl);
    }

    [Theory]
    [InlineData("https://sign-in.sony.com.evil.example/a")]
    [InlineData("http://sign-in.sony.com/a")]
    [InlineData("https://user@sign-in.sony.com/a")]
    [InlineData("https://sign-in.sony.com:444/a")]
    public async Task RejectsUnsafeApprovalAddress(string address)
    {
        var bridge = new FakeSquadBridge(); var vm = new AccountViewModel(bridge);
        await vm.StartQrSignInAsync();
        bridge.QrResult = new(System.Text.Json.JsonSerializer.Serialize(new { active = true, step = "awaiting_approval", approval_url = address }), SquadBridgeError.Ok, null);
        await vm.PollQrStateAsync(); Assert.False(vm.CanOpenQrApprovalUrl); Assert.Null(vm.QrApprovalUrl);
    }

    [Fact]
    public async Task SuccessfulApprovalRefreshesAccountAndStopsPolling()
    {
        var bridge = new FakeSquadBridge(); var vm = new AccountViewModel(bridge);
        await vm.StartQrSignInAsync();
        bridge.SignedIn = true;
        bridge.Status = "{\"signed_in\":true}";
        bridge.QrResult = new("""{"active":false,"step":"signed_in"}""", SquadBridgeError.Ok, null);
        await vm.PollQrStateAsync();
        Assert.True(vm.IsSignedIn); Assert.False(vm.IsQrSignInActive); Assert.Null(vm.QrApprovalUrl);
    }

    [Fact]
    public async Task StartFailureUnavailableAndMalformedStateSafe()
    {
        var unavailable = new AccountViewModel(null); await unavailable.StartQrSignInAsync(); Assert.False(unavailable.IsQrSignInActive);
        var bridge = new FakeSquadBridge { QrStartResult = SquadBridgeError.Busy };
        var vm = new AccountViewModel(bridge); await vm.StartQrSignInAsync(); Assert.False(vm.IsQrSignInActive);
        bridge.QrStartResult = SquadBridgeError.Ok; await vm.StartQrSignInAsync();
        bridge.QrResult = new("invalid secret-like fixture", SquadBridgeError.Ok, null);
        await vm.PollQrStateAsync(); Assert.Null(vm.QrApprovalUrl); Assert.DoesNotContain("fixture", vm.QrStatusMessage);
        await vm.SignOutAsync(); Assert.False(vm.IsQrSignInActive); Assert.Equal(1, bridge.QrCancelCallCount);
    }
}
