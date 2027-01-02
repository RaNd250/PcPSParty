// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Storage;
using Xunit;

namespace SquadDock.Core.Tests.Storage;

public sealed class LoginLaunchPolicyTests
{
    private const string Expected = "\"C:\\Program Files\\Squadock\\Squadock.Windows.exe\" --windows-startup";

    [Fact]
    public void MissingIsDisabledAndRequiresExplicitEnable()
    {
        var state = LoginLaunchPolicy.Inspect(true, false, false, null, Expected);
        Assert.Equal(LoginLaunchState.Disabled, state);
        Assert.Equal(LoginLaunchAction.None, LoginLaunchPolicy.Decide(state, false));
        Assert.Equal(LoginLaunchAction.Create, LoginLaunchPolicy.Decide(state, true));
    }

    [Fact]
    public void ExactPlainStringIsOwnedAndMayBeRemoved()
    {
        var state = LoginLaunchPolicy.Inspect(true, true, true, Expected, Expected);
        Assert.Equal(LoginLaunchState.Enabled, state);
        Assert.Equal(LoginLaunchAction.None, LoginLaunchPolicy.Decide(state, true));
        Assert.Equal(LoginLaunchAction.Remove, LoginLaunchPolicy.Decide(state, false));
    }

    [Theory]
    [InlineData(true, "\"C:\\Other\\Squadock.Windows.exe\" --windows-startup")]
    [InlineData(true, "\"C:\\Program Files\\Squadock\\Squadock.Windows.exe\" --windows-startup --extra")]
    [InlineData(true, "\"C:\\Program Files\\Squadock\\Squadock.Windows.exe\"")]
    [InlineData(true, "")]
    [InlineData(false, Expected)]
    [InlineData(false, null)]
    public void ForeignOrWrongTypeIsNeverOverwrittenOrRemoved(bool plain, string? value)
    {
        var state = LoginLaunchPolicy.Inspect(true, true, plain, value, Expected);
        Assert.Equal(LoginLaunchState.ForeignEntry, state);
        Assert.Equal(LoginLaunchAction.Refuse, LoginLaunchPolicy.Decide(state, true));
        Assert.Equal(LoginLaunchAction.Refuse, LoginLaunchPolicy.Decide(state, false));
    }

    [Theory]
    [InlineData(false, Expected)]
    [InlineData(true, null)]
    public void UnverifiedInstallationNeverChangesRegistry(bool eligible, string? expected)
    {
        var state = LoginLaunchPolicy.Inspect(eligible, false, false, null, expected);
        Assert.Equal(LoginLaunchState.Unavailable, state);
        Assert.Equal(LoginLaunchAction.Refuse, LoginLaunchPolicy.Decide(state, true));
        Assert.Equal(LoginLaunchAction.Refuse, LoginLaunchPolicy.Decide(state, false));
    }
}
