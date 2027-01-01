// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.InteropServices;

namespace SquadDock.Core.SquadBridge;

internal interface IConversationNativeApi
{
    bool HasMessagingExports { get; }
    int ListConversations(IntPtr bridge, out IntPtr json, out IntPtr error);
    int ReadThread(IntPtr bridge, string group, string thread, string before, out IntPtr json, out IntPtr error);
    int SendText(IntPtr bridge, string group, string thread, string text, out IntPtr json, out IntPtr error);
    void CancelMessaging(IntPtr bridge);
}

internal sealed partial class SquadBridgeNativeApi
{
    private bool? _hasMessagingExports;
    public bool HasMessagingExports => _hasMessagingExports ??= MessagingNativeExports.Probe();
    public int ListConversations(IntPtr bridge, out IntPtr json, out IntPtr error)
        => MessagingNativeExports.sb_conversations_json(bridge, out json, out error);
    public int ReadThread(IntPtr bridge, string group, string thread, string before, out IntPtr json, out IntPtr error)
        => MessagingNativeExports.sb_messages_thread_json(bridge, group, thread, before, out json, out error);
    public int SendText(IntPtr bridge, string group, string thread, string text, out IntPtr json, out IntPtr error)
        => MessagingNativeExports.sb_send_text_json(bridge, group, thread, text, out json, out error);
    public void CancelMessaging(IntPtr bridge) => MessagingNativeExports.sb_messages_cancel(bridge);
}

internal static class MessagingNativeExports
{
    private const string Library = SquadBridgeNative.LibraryName;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_conversations_json(IntPtr bridge, out IntPtr json, out IntPtr error);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_messages_thread_json(IntPtr bridge,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string group,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string thread,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string before, out IntPtr json, out IntPtr error);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int sb_send_text_json(IntPtr bridge,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string group,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string thread,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string text, out IntPtr json, out IntPtr error);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void sb_messages_cancel(IntPtr bridge);

    // Probe the same application-local DLL that the existing Windows resolver uses.
    // Missing additive exports do not break voice or sign-in in older DLLs.
    internal static bool Probe()
    {
        if (!OperatingSystem.IsWindows()) return false;
        IntPtr handle = IntPtr.Zero;
        try
        {
            handle = SquadBridgeLibraryResolver.ResolveCore(Library, true, NativeLibrary.TryLoad);
            return new[] { nameof(sb_conversations_json), nameof(sb_messages_thread_json),
                nameof(sb_send_text_json), nameof(sb_messages_cancel) }
                .All(name => NativeLibrary.TryGetExport(handle, name, out _));
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        { return false; }
        finally { if (handle != IntPtr.Zero) NativeLibrary.Free(handle); }
    }
}
