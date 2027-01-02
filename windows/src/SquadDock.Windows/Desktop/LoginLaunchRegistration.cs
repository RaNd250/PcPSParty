// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Win32;
using SquadDock.Core.Storage;

namespace SquadDock.Windows.Desktop;

/// <summary>Current-user startup registration for the normal, installed Windows app only.
/// Never passes command-line data from registry values to a process launcher.</summary>
internal sealed class LoginLaunchRegistration
{
    internal const string StartupArgument = "--windows-startup";
    internal const string EnableFromSetupArgument = "--enable-windows-startup";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Squadock";
    private const string InstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{8F9DAEA0-04C5-4A3F-9D1A-EE07D87A5A9A}_is1";
#if SQUADDOCK_QA_FIXTURE
    // Synthetic UI tests never touch HKCU or HKLM, including reads.
    private bool _fixtureEnabled;
    internal LoginLaunchState Inspect() => _fixtureEnabled ? LoginLaunchState.Enabled : LoginLaunchState.Disabled;
    internal bool TrySet(bool enabled) { _fixtureEnabled = enabled; return true; }
    internal static bool MayLaunchAtLogin() => false;
    internal static bool TryEnableFromSetup() => false;
#else
    private static string? ExpectedCommand()
    {
        if (!Program.VerifiedUnelevatedToken()) return null;
        try
        {
            // Fixed native path; portable/dev/renamed copies and alternate parent
            // junctions cannot claim the registered machine installation.
            if (!Environment.Is64BitProcess || !Environment.Is64BitOperatingSystem) return null;
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)) return null;
            string directory = Path.GetFullPath(Path.Combine(root, "Squadock"));
            string executable = Path.Combine(directory, "Squadock.Windows.exe");
            string? process = Environment.ProcessPath;
            if (process is null || !string.Equals(Path.GetFullPath(process), executable, StringComparison.OrdinalIgnoreCase) || executable.Contains('"')) return null;
            if ((File.GetAttributes(executable) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return null;
            for (DirectoryInfo? ancestor = new(directory); ancestor is not null; ancestor = ancestor.Parent)
                if ((ancestor.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory) return null;
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var installed = machine.OpenSubKey(InstallKey, writable: false);
            if (installed?.GetValue("InstallLocation", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string location ||
                installed.GetValueKind("InstallLocation") != RegistryValueKind.String ||
                !string.Equals(Path.TrimEndingDirectorySeparator(location), directory, StringComparison.OrdinalIgnoreCase)) return null;
            return $"\"{executable}\" {StartupArgument}";
        }
        catch (Exception) { return null; }
    }

    private static LoginLaunchState Inspect(RegistryKey? key, string expected)
    {
        bool exists = key?.GetValueNames().Any(name => string.Equals(name, ValueName, StringComparison.OrdinalIgnoreCase)) == true;
        bool plain = exists && key!.GetValueKind(ValueName) == RegistryValueKind.String;
        string? value = plain ? key!.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string : null;
        return LoginLaunchPolicy.Inspect(true, exists, plain, value, expected);
    }

    internal LoginLaunchState Inspect()
    {
        string? expected = ExpectedCommand();
        if (expected is null) return LoginLaunchState.Unavailable;
        try
        {
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var key = user.OpenSubKey(RunKey, writable: false);
            return Inspect(key, expected);
        }
        catch (Exception) { return LoginLaunchState.Unavailable; }
    }

    internal bool TrySet(bool enabled)
    {
        string? expected = ExpectedCommand();
        if (expected is null) return false;
        try
        {
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var key = user.OpenSubKey(RunKey, writable: true);
            switch (LoginLaunchPolicy.Decide(Inspect(key, expected), enabled))
            {
                case LoginLaunchAction.Refuse: return false;
                case LoginLaunchAction.None: return true;
                case LoginLaunchAction.Create:
                    if (key is null)
                    {
                        using var created = user.CreateSubKey(RunKey, writable: true);
                        if (created is null || Inspect(created, expected) != LoginLaunchState.Disabled) return false;
                        created.SetValue(ValueName, expected, RegistryValueKind.String);
                    }
                    else key.SetValue(ValueName, expected, RegistryValueKind.String);
                    break;
                case LoginLaunchAction.Remove:
                    key!.DeleteValue(ValueName, throwOnMissingValue: false);
                    break;
            }
            return Inspect() == (enabled ? LoginLaunchState.Enabled : LoginLaunchState.Disabled);
        }
        catch (Exception) { return false; }
    }

    internal static bool MayLaunchAtLogin() => new LoginLaunchRegistration().Inspect() == LoginLaunchState.Enabled;
    internal static bool TryEnableFromSetup() => new LoginLaunchRegistration().TrySet(true);
#endif
}
