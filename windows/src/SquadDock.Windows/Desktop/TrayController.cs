// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.InteropServices;

namespace SquadDock.Windows.Desktop;

/// <summary>Application-owned native notification icon; no global hooks. If the icon cannot be created the window must not hide.</summary>
internal sealed class TrayController : IDisposable
{
    private const uint CallbackMessage = 0x8000 + 137, NipMessage = 1, NipIcon = 2, NipTip = 4;
    private const uint Add = 0, Modify = 1, Delete = 2;
    private readonly IntPtr _hwnd;
    private readonly Action _restore, _mute, _exit;
    private readonly SubclassProc _proc;
    private readonly uint _taskbarCreated;
    private readonly IntPtr _icon;
    private readonly bool _ownsIcon;
    private bool _added, _installed, _disposed;
    private string _tooltip = "SquadDock";
    public bool Available => _added && !_disposed;

    public TrayController(IntPtr hwnd, Action restore, Action mute, Action exit, string iconPath)
    {
        _hwnd = hwnd; _restore = restore; _mute = mute; _exit = exit;
        _proc = Dispatch;
        _icon = File.Exists(iconPath) ? LoadImageW(IntPtr.Zero, iconPath, 1, 0, 0, 0x0050) : IntPtr.Zero;
        _ownsIcon = _icon != IntPtr.Zero;
        if (!_ownsIcon) _icon = LoadIconW(IntPtr.Zero, (IntPtr)32512);
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        if (hwnd == IntPtr.Zero) return;
        _installed = SetWindowSubclass(hwnd, _proc, (UIntPtr)1, UIntPtr.Zero);
        if (_installed) _added = Send(Add);
    }

    public void SetMicState(bool active, bool recording = false)
    {
        string next = (active ? "SquadDock — microphone ON" : "SquadDock — microphone off") + (recording ? " · RECORDING PARTY VOICE" : "");
        if (next == _tooltip) return;
        _tooltip = next;
        if (Available) Send(Modify);
    }

    private bool Send(uint command)
    {
        var data = new NotifyIconData { Size = (uint)Marshal.SizeOf<NotifyIconData>(), Hwnd = _hwnd, Id = 1, Flags = NipMessage | NipIcon | NipTip, CallbackMessage = CallbackMessage, Icon = _icon, Tip = _tooltip, Info = "", InfoTitle = "" };
        return Shell_NotifyIconW(command, ref data);
    }

    private IntPtr Dispatch(IntPtr hwnd, uint message, UIntPtr wparam, IntPtr lparam, UIntPtr id, UIntPtr reference)
    {
        try
        {
            if (_taskbarCreated != 0 && message == _taskbarCreated)
            {
                _added = Send(Add);
                if (!_added) _restore();
            }
            else if (message == CallbackMessage)
            {
                uint action = unchecked((uint)lparam.ToInt64()) & 0xFFFF;
                if (action == 0x0202 || action == 0x0203) _restore(); // left click/double click
                if (action == 0x0205) ShowMenu(); // right click
                return IntPtr.Zero;
            }
        }
        catch (Exception) { }
        return DefSubclassProc(hwnd, message, wparam, lparam);
    }

    private void ShowMenu()
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            AppendMenuW(menu, 0, (UIntPtr)1, "Open SquadDock");
            AppendMenuW(menu, 0, (UIntPtr)2, "Mute microphone");
            AppendMenuW(menu, 0, (UIntPtr)3, "Exit");
            GetCursorPos(out Point point); SetForegroundWindow(_hwnd);
            uint cmd = TrackPopupMenu(menu, 0x0102, point.X, point.Y, 0, _hwnd, IntPtr.Zero);
            if (cmd == 1) _restore(); else if (cmd == 2) _mute(); else if (cmd == 3) _exit();
        }
        finally { DestroyMenu(menu); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_added) Send(Delete);
        if (_installed) RemoveWindowSubclass(_hwnd, _proc, (UIntPtr)1);
        _added = _installed = false;
        if (_ownsIcon) DestroyIcon(_icon);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size; public IntPtr Hwnd; public uint Id, Flags, CallbackMessage; public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags; public Guid GuidItem; public IntPtr BalloonIcon;
    }
    private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, UIntPtr wparam, IntPtr lparam, UIntPtr id, UIntPtr reference);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Shell_NotifyIconW(uint message, ref NotifyIconData data);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr reference);
    [DllImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, UIntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint RegisterWindowMessageW(string message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern IntPtr LoadIconW(IntPtr instance, IntPtr name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern IntPtr LoadImageW(IntPtr instance, string name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string text);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr hwnd);
}
