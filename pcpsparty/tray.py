"""Windows notification-area icon for our own application; no extra dependencies."""
import ctypes as c
import os
from ctypes import wintypes as w
from . import APP_NAME

WM_TRAY = 0x8001
WM_LBUTTONUP, WM_LBUTTONDBLCLK, WM_RBUTTONUP = 0x202, 0x203, 0x205
NIM_ADD, NIM_DELETE = 0, 2
NIF_MESSAGE, NIF_ICON, NIF_TIP = 1, 2, 4
LRESULT = c.c_ssize_t
# Define the native callback type only where Windows provides it.
WNDPROC = getattr(c, "WINFUNCTYPE", c.CFUNCTYPE)(LRESULT, w.HWND, w.UINT, w.WPARAM, w.LPARAM)


class WindowClass(c.Structure):
    _fields_ = [
        ("style", w.UINT), ("proc", WNDPROC), ("class_extra", c.c_int),
        ("window_extra", c.c_int), ("instance", w.HINSTANCE), ("icon", w.HICON),
        ("cursor", w.HANDLE), ("background", w.HBRUSH), ("menu", w.LPCWSTR),
        ("name", w.LPCWSTR),
    ]


class NotifyIcon(c.Structure):
    # Full NOTIFYICONDATAW layout (GUID and balloon icon fields included).
    _fields_ = [
        ("size", w.DWORD), ("hwnd", w.HWND), ("id", w.UINT),
        ("flags", w.UINT), ("callback", w.UINT), ("icon", w.HICON),
        ("tip", w.WCHAR * 128), ("state", w.DWORD), ("state_mask", w.DWORD),
        ("info", w.WCHAR * 256), ("version", w.UINT), ("title", w.WCHAR * 64),
        ("info_flags", w.DWORD), ("guid", c.c_ubyte * 16), ("balloon_icon", w.HICON),
    ]


def _api(dll, name, args, restype):
    fn = getattr(dll, name)
    fn.argtypes, fn.restype = args, restype
    return fn


class WindowsTray:
    """Own hidden Win32 window. Tk handles the UI; callbacks are queued on Tk."""

    def __init__(self, root, icon_path, restore, exit_app):
        if os.name != "nt":
            raise OSError("Windows notification area unavailable")
        self.root, self.restore, self.exit_app = root, restore, exit_app
        self.hwnd = self.icon = self.instance = None
        self.registered = self.added = False
        self.name = f"{APP_NAME}Tray_{os.getpid()}_{id(self)}"
        self.proc = WNDPROC(self._window_proc)  # Keep callback alive until destroyed.
        user = c.WinDLL("user32", use_last_error=True)
        shell = c.WinDLL("shell32", use_last_error=True)
        kernel = c.WinDLL("kernel32", use_last_error=True)
        self.defproc = _api(user, "DefWindowProcW", [w.HWND, w.UINT, w.WPARAM, w.LPARAM], LRESULT)
        self.register = _api(user, "RegisterClassW", [c.POINTER(WindowClass)], w.ATOM)
        self.unregister = _api(user, "UnregisterClassW", [w.LPCWSTR, w.HINSTANCE], w.BOOL)
        self.create = _api(user, "CreateWindowExW", [w.DWORD, w.LPCWSTR, w.LPCWSTR, w.DWORD,
                           c.c_int, c.c_int, c.c_int, c.c_int, w.HWND, w.HMENU,
                           w.HINSTANCE, w.LPVOID], w.HWND)
        self.destroy = _api(user, "DestroyWindow", [w.HWND], w.BOOL)
        self.load_icon = _api(user, "LoadImageW", [w.HINSTANCE, w.LPCWSTR, w.UINT, c.c_int,
                              c.c_int, w.UINT], w.HANDLE)
        self.destroy_icon = _api(user, "DestroyIcon", [w.HICON], w.BOOL)
        self.notify = _api(shell, "Shell_NotifyIconW", [w.DWORD, c.POINTER(NotifyIcon)], w.BOOL)
        self.menu_create = _api(user, "CreatePopupMenu", [], w.HMENU)
        self.menu_append = _api(user, "AppendMenuW", [w.HMENU, w.UINT, c.c_size_t, w.LPCWSTR], w.BOOL)
        self.menu_destroy = _api(user, "DestroyMenu", [w.HMENU], w.BOOL)
        self.cursor = _api(user, "GetCursorPos", [c.POINTER(w.POINT)], w.BOOL)
        self.foreground = _api(user, "SetForegroundWindow", [w.HWND], w.BOOL)
        self.popup = _api(user, "TrackPopupMenu", [w.HMENU, w.UINT, c.c_int, c.c_int,
                          c.c_int, w.HWND, c.c_void_p], w.UINT)
        self.post = _api(user, "PostMessageW", [w.HWND, w.UINT, w.WPARAM, w.LPARAM], w.BOOL)
        get_module = _api(kernel, "GetModuleHandleW", [w.LPCWSTR], w.HMODULE)
        register_message = _api(user, "RegisterWindowMessageW", [w.LPCWSTR], w.UINT)
        self.taskbar_created = register_message("TaskbarCreated")
        try:
            self.instance = get_module(None)
            wc = WindowClass()
            wc.proc, wc.instance, wc.name = self.proc, self.instance, self.name
            if not self.register(c.byref(wc)):
                raise c.WinError(c.get_last_error())
            self.registered = True
            # Hidden top-level window receives Explorer's TaskbarCreated broadcast.
            self.hwnd = self.create(0, self.name, APP_NAME, 0, 0, 0, 0, 0,
                                    None, None, self.instance, None)
            if not self.hwnd:
                raise c.WinError(c.get_last_error())
            self.icon = self.load_icon(None, str(icon_path), 1, 0, 0, 0x10 | 0x40)
            if not self.icon:
                raise OSError(f"Could not load {APP_NAME} tray icon")
            if not self.show():
                raise OSError(f"Could not add {APP_NAME} notification icon")
        except Exception:
            self.close()
            raise

    def _data(self):
        data = NotifyIcon()
        data.size, data.hwnd, data.id = c.sizeof(NotifyIcon), self.hwnd, 1
        data.flags, data.callback, data.icon = NIF_MESSAGE | NIF_ICON | NIF_TIP, WM_TRAY, self.icon
        data.tip = APP_NAME
        return data

    def show(self):
        if self.added:
            return True
        self.added = bool(self.hwnd and self.icon and self.notify(NIM_ADD, c.byref(self._data())))
        return self.added

    def _window_proc(self, hwnd, message, wp, lp):
        try:
            if message == WM_TRAY:
                if lp in (WM_LBUTTONUP, WM_LBUTTONDBLCLK):
                    self.root.after_idle(self.restore)
                elif lp == WM_RBUTTONUP:
                    self._menu(hwnd)
                return 0
            if self.taskbar_created and message == self.taskbar_created:
                self.added = False
                if not self.show():
                    # Explorer restarted and registration failed: don't strand hidden UI.
                    self.root.after_idle(self.restore)
                return 0
        except Exception:
            # Never propagate Python exceptions through a Windows callback.
            pass
        return self.defproc(hwnd, message, wp, lp)

    def _menu(self, hwnd):
        menu = self.menu_create()
        if not menu:
            self.root.after_idle(self.restore)
            return
        try:
            if not (self.menu_append(menu, 0, 1, f"Open {APP_NAME}")
                    and self.menu_append(menu, 0, 2, "Exit")):
                self.root.after_idle(self.restore)
                return
            pt = w.POINT()
            if not self.cursor(c.byref(pt)):
                self.root.after_idle(self.restore)
                return
            self.foreground(hwnd)
            # TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY
            command = self.popup(menu, 0x100 | 0x2 | 0x80, pt.x, pt.y, 0, hwnd, None)
            self.post(hwnd, 0, 0, 0)  # WM_NULL for standard tray-menu dismissal
            if command == 1:
                self.root.after_idle(self.restore)
            elif command == 2:
                self.root.after_idle(self.exit_app)
        finally:
            self.menu_destroy(menu)

    def close(self):
        if self.added:
            self.notify(NIM_DELETE, c.byref(self._data()))
            self.added = False
        if self.hwnd:
            self.destroy(self.hwnd)
            self.hwnd = None
        if self.icon:
            self.destroy_icon(self.icon)
            self.icon = None
        if self.registered:
            self.unregister(self.name, self.instance)
            self.registered = False
