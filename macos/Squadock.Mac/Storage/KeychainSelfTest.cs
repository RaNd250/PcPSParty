// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Psn;

namespace Squadock.Mac.Storage;

internal static class KeychainSelfTest
{
    internal static int Run()
    {
        if (!OperatingSystem.IsMacOS() ||
            Environment.GetEnvironmentVariable("SQUADOCK_DISPOSABLE_CI") != "1")
            return 2;
        // Only a dedicated CI item and synthetic values are used. No account
        // sessions, user credentials or other Keychain items are touched.
        var store = new MacKeychainTokenStore(testing: true);
        try
        {
            store.Clear();
            if (store.Load() is not null) return 1;
            var first = new PsnTokens("synthetic-test-one", null, 123, null);
            var second = new PsnTokens("synthetic-test-two", "synthetic-refresh", 456, null);
            store.Save(first);
            if (store.Load() != first) return 1;
            store.Save(second);
            if (new MacKeychainTokenStore(testing: true).Load() != second) return 1;
            store.Clear();
            if (store.Load() is not null) return 1;
            Console.WriteLine("macOS Keychain synthetic save/load/update/clear verified.");
            return 0;
        }
        finally { store.Clear(); }
    }
}
