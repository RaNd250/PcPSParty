// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.InteropServices;
if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
{
    Console.Error.WriteLine("This offline smoke check requires a native Apple Silicon process.");
    return 2;
}
if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]) ||
    Path.GetFileName(args[0]) != "libsquaddock_party_bridge_shared.dylib" ||
    !File.Exists(args[0]))
{
    Console.Error.WriteLine("Provide the absolute path to the exact CI-built arm64 bridge dylib.");
    return 2;
}
try
{
    var handle = NativeLibrary.Load(args[0]);
    try
    {
        foreach (var export in new[]
        {
            "sb_open", "sb_close", "sb_friends_json", "sb_conversations_json",
            "sb_messages_thread_json", "sb_send_text_json", "sb_join",
            "sb_send_microphone", "sb_free_string"
        })
        {
            if (!NativeLibrary.TryGetExport(handle, export, out var address) || address == IntPtr.Zero)
            {
                Console.Error.WriteLine($"Missing native bridge export: {export}");
                return 1;
            }
        }
        Console.WriteLine("Apple Silicon native library load and nine offline ABI export checks passed.");
        return 0;
    }
    finally { NativeLibrary.Free(handle); }
}
catch (Exception error) when (error is DllNotFoundException or BadImageFormatException)
{
    Console.Error.WriteLine($"Native bridge load failed: {error.GetType().Name}");
    return 1;
}
