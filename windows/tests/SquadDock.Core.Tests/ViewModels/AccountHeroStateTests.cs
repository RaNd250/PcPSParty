// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.ViewModels;
using SquadDock.Core.Tests.SquadBridge;
using Xunit;
namespace SquadDock.Core.Tests.ViewModels;
public class AccountHeroStateTests
{
    [Fact] public void SignedInWithoutProviderIdentityRemainsAnonymous()
    {
        var vm = new AccountViewModel(new FakeSquadBridge());
        vm.ApplyStatusJson("""{"signed_in":true,"party":null}""");
        Assert.True(vm.IsSignedIn); Assert.Null(vm.Identity);
        vm.ApplyStatusJson("""{"signed_in":true,"party":{"stage":"live","members":[{"you":false,"online_id":"Other"}]}}""");
        Assert.Null(vm.Identity);
    }
    [Fact] public void VerifiedOwnRowAllowsOnlineIdAndInitialsWithoutAvatar()
    {
        var vm = new AccountViewModel(new FakeSquadBridge());
        vm.ApplyStatusJson("""{"signed_in":true,"party":{"stage":"live","members":[{"account_id":"1","you":true,"online_id":"QA Gamer"},{"you":false,"online_id":"Other"}]}}""");
        Assert.Equal("Signed in as QA Gamer",vm.Identity!.Title);
        Assert.Equal("QA",vm.Identity.Initials); Assert.Null(vm.Identity.AvatarUrl);
        vm.ApplyStatusJson("""{"signed_in":true,"party":null}"""); Assert.Equal("QA Gamer",vm.Identity!.OnlineId);
        vm.ApplyStatusJson("""{"signed_in":false,"party":null}"""); Assert.Null(vm.Identity);
    }
    [Fact] public void ProviderAvatarAllowedOnlyFromSupportedHttpsHostAndClearsOnUnknown()
    {
        var vm=new AccountViewModel(new FakeSquadBridge());
        vm.ApplyStatusJson("""{"signed_in":true,"party":{"stage":"live","members":[{"account_id":"1","you":true,"online_id":"QA","avatar_url":"https://image.playstation.com/example.png"}]}}""");
        Assert.NotNull(vm.Identity!.AvatarUrl);
        vm.ApplyStatusJson("""{"signed_in":true,"party":{"stage":"live","members":[{"account_id":"1","you":true,"online_id":"QA","avatar_url":"https://example.invalid/avatar.png"}]}}""");
        Assert.Null(vm.Identity!.AvatarUrl);
        vm.ApplyStatusJson(null); Assert.Null(vm.Identity);
    }
    [Fact] public void AmbiguousSelfRowsDoNotSelectAnotherPerson()
    {
        var vm=new AccountViewModel(new FakeSquadBridge());
        vm.ApplyStatusJson("""{"signed_in":true,"party":{"stage":"live","members":[{"account_id":"1","you":true,"online_id":"QA"},{"account_id":"2","you":true,"online_id":"Other"}]}}""");
        Assert.Null(vm.Identity);
    }
    [Fact] public async Task StartingNewApprovalClearsPreviousIdentity()
    {
        var vm = new AccountViewModel(new FakeSquadBridge());
        vm.ApplyStatusJson("""{"signed_in":true,"party":{"stage":"live","members":[{"account_id":"1","you":true,"online_id":"QA"}]}}""");
        Assert.NotNull(vm.Identity);
        await vm.StartQrSignInAsync();
        Assert.Null(vm.Identity);
    }
    [Fact] public void InvalidSelfAccountIdIsNeverDisplayed()
    {
        var vm = new AccountViewModel(new FakeSquadBridge());
        vm.ApplyStatusJson("""{"signed_in":true,"party":{"stage":"live","members":[{"you":true,"online_id":"QA"}]}}""");
        Assert.Null(vm.Identity);
    }
    [Fact] public void NativeCachedIdentityWorksImmediatelyWithoutParty()
    {
        var vm = new AccountViewModel(new FakeSquadBridge());
        vm.ApplyStatusJson("""{"signed_in":true,"identity":{"online_id":"QA Self","avatar_url":null},"party":null}""");
        Assert.Equal("Signed in as QA Self",vm.Identity!.Title);
        Assert.Null(vm.Identity.AvatarUrl);
        vm.ApplyStatusJson("""{"signed_in":true,"party":{"stage":"live","members":[{"account_id":"1","you":true,"online_id":"Other"}]}}""");
        Assert.Equal("QA Self",vm.Identity!.OnlineId);
        vm.ApplyStatusJson("""{"signed_in":true,"identity":{"online_id":"QA Switched","avatar_url":"https://image.playstation.com/qa.png"},"party":null}""");
        Assert.Equal("QA Switched",vm.Identity!.OnlineId); Assert.NotNull(vm.Identity.AvatarUrl);
        vm.ApplyStatusJson("""{"signed_in":false,"party":null}"""); Assert.Null(vm.Identity);
    }
    [Fact] public void NativeMalformedIdentityClearsAndRejectsFallbackUntilNewApproval()
    {
        var vm = new AccountViewModel(new FakeSquadBridge());
        vm.ApplyStatusJson("""{"signed_in":true,"identity":{"online_id":"QA","avatar_url":null},"party":null}""");
        vm.ApplyStatusJson("""{"signed_in":true,"identity":{},"party":null}""");
        Assert.Null(vm.Identity);
        vm.ApplyStatusJson("""{"signed_in":true,"party":{"stage":"live","members":[{"account_id":"1","you":true,"online_id":"Other"}]}}""");
        Assert.Null(vm.Identity);
    }
    [Fact] public void AutoNavRequiresNewExplicitApprovedAndActuallySignedInExactlyOnce()
    {
        var nav = new AccountApprovalNavigation();
        Assert.False(nav.Observe(true,QrSignInStep.SignedIn));
        nav.Begin(false);
        Assert.False(nav.Observe(true,QrSignInStep.AwaitingApproval));
        Assert.False(nav.Observe(false,QrSignInStep.SignedIn));
        Assert.True(nav.Observe(true,QrSignInStep.SignedIn));
        Assert.False(nav.Observe(true,QrSignInStep.SignedIn));
    }
    [Fact] public void CancelFailureAndExistingSessionDoNotAutoNavigate()
    {
        var nav = new AccountApprovalNavigation();
        nav.Begin(false); nav.Cancel(); Assert.False(nav.Observe(true,QrSignInStep.SignedIn));
        nav.Begin(false); Assert.False(nav.Observe(false,QrSignInStep.Failed)); Assert.False(nav.Observe(true,QrSignInStep.SignedIn));
        nav.Begin(true); Assert.False(nav.Observe(true,QrSignInStep.SignedIn));
    }
}
