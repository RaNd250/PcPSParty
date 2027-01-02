// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Storage;

public enum LoginLaunchState { Unavailable, Disabled, Enabled, ForeignEntry }
public enum LoginLaunchAction { Refuse, None, Create, Remove }

/// <summary>Pure ownership decision. The Windows adapter must first verify the running
/// executable, registered installation, normal user token and entry type.</summary>
public static class LoginLaunchPolicy
{
    public static LoginLaunchState Inspect(bool eligible, bool exists, bool plainString, string? value, string? expected) =>
        !eligible || string.IsNullOrEmpty(expected) ? LoginLaunchState.Unavailable :
        !exists ? LoginLaunchState.Disabled :
        plainString && string.Equals(value, expected, StringComparison.Ordinal) ? LoginLaunchState.Enabled : LoginLaunchState.ForeignEntry;

    public static LoginLaunchAction Decide(LoginLaunchState state, bool enable) => (state, enable) switch
    {
        (LoginLaunchState.Disabled, true) => LoginLaunchAction.Create,
        (LoginLaunchState.Enabled, false) => LoginLaunchAction.Remove,
        (LoginLaunchState.Disabled, false) or (LoginLaunchState.Enabled, true) => LoginLaunchAction.None,
        _ => LoginLaunchAction.Refuse
    };
}
