// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SquadDock.Core.SquadBridge;

namespace SquadDock.Windows;

/// <summary>Headless offline native DLL smoke. Opens a blank bridge, reads local status and closes it. Never signs in or makes a PSN request.</summary>
internal static class NativeBridgeSmoke
{
    public static int Run()
    {
        try
        {
            var (bridge, _) = SquadBridgeClient.TryOpen();
            if (bridge is null) return Fail("native bridge did not load/open");
            using (bridge)
            {
                if (bridge.IsSignedIn()) return Fail("unexpected nonblank bridge state");
                string? status = bridge.StatusJson();
                if (status is null) return Fail("native status returned null");
                using JsonDocument document = JsonDocument.Parse(status);
                if (document.RootElement.ValueKind != JsonValueKind.Object ||
                    !document.RootElement.TryGetProperty("signed_in", out JsonElement signedIn) ||
                    signedIn.ValueKind != JsonValueKind.False)
                    return Fail("native status did not confirm signed out");
                // Verify the exact packaged optional ABI is loadable without signed-in I/O.
                // The normal client still supports older DLLs with messaging disabled.
                bool messagingAvailable = bridge is IConversationBridge messaging && messaging.IsMessagingAvailable;
                if (!messagingAvailable) return Fail("packaged messaging exports unavailable");
                Console.WriteLine(JsonSerializer.Serialize(new { nativeBridge = "ok", signedIn = false, partyAvailable = bridge.PartyAvailable(), messagingAvailable }));
                return 0;
            }
        }
        catch (Exception) { return Fail("native load/status failed"); }
    }

    private static int Fail(string reason)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { nativeBridge = "failed", reason }));
        return 1;
    }
}
