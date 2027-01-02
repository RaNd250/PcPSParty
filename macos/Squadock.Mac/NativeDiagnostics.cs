// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.InteropServices;

namespace Squadock.Mac;

// Read-only bundle diagnostics. No sign-in, Keychain item lookup, microphone
// permission, network, recording, or personal data is involved.
internal static class NativeDiagnostics
{
    internal static (bool Ok, string Message) CheckBundle()
    {
        if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
            return (false, "Native Apple Silicon process required.");
        try
        {
            if (!Check("libsquaddock_party_bridge_shared.dylib",
                "sb_open", "sb_close", "sb_friends_json", "sb_conversations_json",
                "sb_messages_thread_json", "sb_send_text_json", "sb_join",
                "sb_send_microphone", "sb_free_string"))
                return (false, "Native bridge is missing or incompatible.");
            if (!Check("libsquadock_macos_storage.dylib",
                "squadock_keychain_save", "squadock_keychain_load", "squadock_keychain_clear"))
                return (false, "Keychain adapter is missing or incompatible.");
            if (!Check("libsquadock_macos_audio.dylib",
                "squadock_audio_selftest", "squadock_audio_open", "squadock_audio_close",
                "squadock_mic_authorized", "squadock_request_mic_permission"))
                return (false, "CoreAudio adapter is missing or incompatible.");
            if (Audio.MacPartyAudio.SelfTest() != 0)
                return (false, "Synthetic PCM buffer test failed.");
            return (true, "Native bridge, Keychain adapter and synthetic CoreAudio checks passed. Live account, microphone and party voice are not tested.");
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or
                                   EntryPointNotFoundException or InvalidOperationException)
        {
            return (false, "A native library could not be loaded.");
        }
    }

    private static bool Check(string name, params string[] exports)
    {
        string path = Path.Combine(AppContext.BaseDirectory, name);
        if (!File.Exists(path) || !NativeLibrary.TryLoad(path, out IntPtr handle)) return false;
        try { return exports.All(x => NativeLibrary.TryGetExport(handle, x, out var p) && p != IntPtr.Zero); }
        finally { NativeLibrary.Free(handle); }
    }
}
