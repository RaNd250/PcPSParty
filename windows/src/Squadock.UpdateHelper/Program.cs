// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SquadDock.Windows.Desktop;

namespace SquadDock.UpdateHelper;

/// <summary>Separate fixed-name Windows helper foundation. Existing Inno setup
/// refuses all running GUI clients; a privileged helper must not be a second GUI
/// instance. This draft intentionally exposes ONLY a synthetic headless self-test.
/// No production key, UAC, signing enrollment, IPC, registry/ACL writes, installer
/// invocation or WinUI/PSN initialization. Any other invocation refuses quietly.</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 1 || args[0] != "--self-test") return 5;
        if (!OperatingSystem.IsWindows()) return 5;
        bool acl = ProtectedBetaStageAcl.SelfTest();
        bool journal = ProtectedBetaJournalAnchor.SelfTest();
        bool pipe = BetaPipeNative.SelfTest();
        Console.WriteLine(JsonSerializer.Serialize(new { helper="draft", executionEnabled=false, acl, journal, pipe }));
        return acl && journal && pipe ? 0 : 1;
    }
}
