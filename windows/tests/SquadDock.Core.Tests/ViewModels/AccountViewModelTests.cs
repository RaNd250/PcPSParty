// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Psn;
using SquadDock.Core.Storage;
using SquadDock.Core.Tests.SquadBridge;
using SquadDock.Core.ViewModels;
using Xunit;

namespace SquadDock.Core.Tests.ViewModels;

public class AccountViewModelTests
{
    [Fact]
    public void Constructor_NullBridge_IsUnavailableAndNotSignedIn()
    {
        var vm = new AccountViewModel(bridge: null);

        Assert.False(vm.IsBridgeAvailable);
        Assert.False(vm.IsSignedIn);
        Assert.False(vm.CanSignOut);
        Assert.Contains("unavailable", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Constructor_BridgeSignedIn_ReflectsInitialState()
    {
        var bridge = new FakeSquadBridge { SignedIn = true };
        var vm = new AccountViewModel(bridge);

        Assert.True(vm.IsBridgeAvailable);
        Assert.True(vm.IsSignedIn);
        Assert.True(vm.CanSignOut);
    }

    [Fact]
    public async Task RefreshAsync_NullBridge_IsANoOp()
    {
        var vm = new AccountViewModel(bridge: null);
        await vm.RefreshAsync();
        Assert.False(vm.IsSignedIn);
    }

    [Fact]
    public async Task RefreshAsync_PicksUpBridgeSignInChange()
    {
        var bridge = new FakeSquadBridge { SignedIn = false };
        var vm = new AccountViewModel(bridge);
        Assert.False(vm.IsSignedIn);

        bridge.SignedIn = true;
        bridge.Status = "{\"signed_in\":true}";
        await vm.RefreshAsync();

        Assert.True(vm.IsSignedIn);
    }

    [Fact]
    public async Task RefreshWhenLoadedButStatusUnavailableDoesNotClaimSignedOut()
    {
        var bridge = new FakeSquadBridge { Status = null };
        var vm = new AccountViewModel(bridge);
        await vm.RefreshAsync();
        Assert.True(vm.IsBridgeAvailable);
        Assert.Contains("status unavailable", vm.StatusMessage);
    }

    [Fact]
    public async Task SignOutAsync_NullBridge_IsANoOp()
    {
        var vm = new AccountViewModel(bridge: null);
        await vm.SignOutAsync();
        Assert.False(vm.IsSignedIn);
    }

    [Fact]
    public async Task SignOutAsync_CallsBridgeSignOutAndClearsLocalState()
    {
        var bridge = new FakeSquadBridge { SignedIn = true };
        var vm = new AccountViewModel(bridge);

        await vm.SignOutAsync();

        Assert.Equal(1, bridge.SignOutCallCount);
        Assert.False(vm.IsSignedIn);
        Assert.False(vm.CanSignOut);
    }

    [Fact]
    public async Task SignOutAsync_ClearsThePersistedTokenStore()
    {
        var bridge = new FakeSquadBridge { SignedIn = true };
        var tokenStore = new InMemoryTokenStore();
        tokenStore.Save(new PsnTokens("access", null, 1, null));
        var vm = new AccountViewModel(bridge, tokenStore);

        await vm.SignOutAsync();

        Assert.Null(tokenStore.Load());
    }

    [Fact]
    public void ClearStoredTokens_WithoutABridge_StillClearsTheTokenStore()
    {
        var tokenStore = new InMemoryTokenStore();
        tokenStore.Save(new PsnTokens("access", null, 1, null));
        var vm = new AccountViewModel(bridge: null, tokenStore);

        vm.ClearStoredTokens();

        Assert.Null(tokenStore.Load());
    }

    [Fact]
    public void ApplyStatusJson_SignedInTrue_UpdatesState()
    {
        var bridge = new FakeSquadBridge { SignedIn = false };
        var vm = new AccountViewModel(bridge);

        vm.ApplyStatusJson("{\"signed_in\":true,\"microphone_enabled\":false,\"party\":null}");

        Assert.True(vm.IsSignedIn);
        Assert.Equal("Signed in.", vm.StatusMessage);
    }

    [Fact]
    public void ApplyStatusJson_SignedInFalse_UpdatesState()
    {
        var bridge = new FakeSquadBridge { SignedIn = true };
        var vm = new AccountViewModel(bridge);

        vm.ApplyStatusJson("{\"signed_in\":false,\"microphone_enabled\":false,\"party\":null}");

        Assert.False(vm.IsSignedIn);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"signed_in\":\"yes\"}")]
    [InlineData("{}")]
    public void ApplyStatusJson_MalformedOrIrrelevantPayload_DeniesAccountState(string? malformed)
    {
        var bridge = new FakeSquadBridge { SignedIn = true };
        var vm = new AccountViewModel(bridge);

        vm.ApplyStatusJson(malformed);

        Assert.False(vm.IsSignedIn);
        Assert.Contains("status unavailable", vm.StatusMessage);
    }

    [Fact]
    public void ApplyStatusJson_NeverIncludesAnyTokenOrSecretLookingText()
    {
        var bridge = new FakeSquadBridge { SignedIn = true };
        var vm = new AccountViewModel(bridge);

        vm.ApplyStatusJson("{\"signed_in\":true,\"npsso\":\"should-never-surface\"}");

        Assert.DoesNotContain("should-never-surface", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void PropertyChanged_FiresWhenSignedInStateChanges()
    {
        var bridge = new FakeSquadBridge { SignedIn = false };
        var vm = new AccountViewModel(bridge);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.ApplyStatusJson("{\"signed_in\":true}");

        Assert.Contains(nameof(AccountViewModel.IsSignedIn), raised);
        Assert.Contains(nameof(AccountViewModel.StatusMessage), raised);
    }
}
