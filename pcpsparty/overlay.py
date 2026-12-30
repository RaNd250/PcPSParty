"""Opt-in desktop overlay; no game interaction, hooks, audio or capture."""

import ctypes
import os

WS_EX_TRANSPARENT = 0x20
WS_EX_TOOLWINDOW = 0x80
WS_EX_LAYERED = 0x80000
WS_EX_NOACTIVATE = 0x08000000
REQUIRED_STYLE = WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE


def overlay_lines(party):
    """Pure display text. A microphone label is a simulated state, never speech."""
    if party.room is None:
        return ("Offline demo • no PSN or audio", "No demo room", "Mic inactive")
    mode = "Open Mic" if party.mic_mode == "open" else "Push to Talk"
    state = "muted" if party.muted else "active (simulated)" if party.mic_active else "idle"
    peers = list(party.participants)
    roster = ", ".join(peers[:5])
    if len(peers) > 5:
        roster += f" +{len(peers)-5}"
    return ("Offline demo • no PSN or audio", f"Room: {party.current}",
            f"{mode}: {state}", roster)


def corner_position(area, size, corner, margin=16):
    left, top, right, bottom = area
    width, height = size
    x = left + margin if corner.endswith("left") else right - width - margin
    y = top + margin if corner.startswith("top") else bottom - height - margin
    return max(left, x), max(top, y)


def own_windows_style(window):
    """Style our own Tk wrapper HWND only; fail closed without modifying others."""
    if os.name != "nt":
        return False
    from ctypes import wintypes as w
    user = ctypes.WinDLL("user32", use_last_error=True)
    pointer = ctypes.c_ssize_t
    get_long = getattr(user, "GetWindowLongPtrW", user.GetWindowLongW)
    set_long = getattr(user, "SetWindowLongPtrW", user.SetWindowLongW)
    get_long.argtypes = [w.HWND, ctypes.c_int]
    get_long.restype = pointer
    set_long.argtypes = [w.HWND, ctypes.c_int, pointer]
    set_long.restype = pointer
    user.GetAncestor.argtypes = [w.HWND, w.UINT]
    user.GetAncestor.restype = w.HWND
    user.GetWindowThreadProcessId.argtypes = [w.HWND, ctypes.POINTER(w.DWORD)]
    user.GetWindowThreadProcessId.restype = w.DWORD
    user.SetWindowPos.argtypes = [w.HWND, w.HWND, ctypes.c_int, ctypes.c_int,
                                  ctypes.c_int, ctypes.c_int, w.UINT]
    user.SetWindowPos.restype = w.BOOL
    hwnd = user.GetAncestor(window.winfo_id(), 2)  # GA_ROOT, Tk's wrapper window.
    pid = w.DWORD()
    if not hwnd or not user.GetWindowThreadProcessId(hwnd, ctypes.byref(pid)) or pid.value != os.getpid():
        return False
    index = -20  # GWL_EXSTYLE
    original = get_long(hwnd, index)
    ctypes.set_last_error(0)
    previous = set_long(hwnd, index, original | REQUIRED_STYLE)
    if previous == 0 and ctypes.get_last_error():
        return False
    # Refresh the non-client frame, preserve position/size, don't activate.
    SWP_NOSIZE, SWP_NOMOVE, SWP_NOACTIVATE, SWP_FRAMECHANGED = 1, 2, 0x10, 0x20
    flags = SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_FRAMECHANGED
    if not user.SetWindowPos(hwnd, w.HWND(-1), 0, 0, 0, 0, flags):  # HWND_TOPMOST
        set_long(hwnd, index, original)
        return False
    actual = get_long(hwnd, index)
    return (actual & REQUIRED_STYLE) == REQUIRED_STYLE


def primary_area(root):
    if os.name == "nt":
        from ctypes import wintypes as w
        user = ctypes.WinDLL("user32", use_last_error=True)
        user.SystemParametersInfoW.argtypes = [w.UINT, w.UINT, ctypes.c_void_p, w.UINT]
        user.SystemParametersInfoW.restype = w.BOOL
        area = w.RECT()
        if user.SystemParametersInfoW(0x0030, 0, ctypes.byref(area), 0):  # SPI_GETWORKAREA
            return area.left, area.top, area.right, area.bottom
    return 0, 0, root.winfo_screenwidth(), root.winfo_screenheight()


class DesktopOverlay:
    """Own-window, opt-in overlay. User controls it from the main app."""

    def __init__(self, root, party):
        self.root, self.party = root, party
        self.window = None
        self.text = None
        self.click_through = False
        self.corner = "top-right"
        self._display_key = None

    @property
    def visible(self):
        return self.window is not None

    def show(self):
        import tkinter as tk
        if self.window is not None:
            return self.click_through
        window = tk.Toplevel(self.root)
        self.window = window
        try:
            window.withdraw()
            window.overrideredirect(True)
            window.attributes("-topmost", True)
            window.configure(bg="#17222f")
            try:
                window.attributes("-alpha", 0.94)
            except tk.TclError:
                pass
            self.text = tk.Label(window, text="", bg="#17222f", fg="#f4f8ff",
                                 justify="left", anchor="w", padx=13, pady=10,
                                 font=("TkDefaultFont", 10), wraplength=325)
            self.text.pack(fill="both", expand=True)
            window.update_idletasks()
            self.refresh()
            try:
                self.click_through = own_windows_style(window)
            except (OSError, AttributeError, ctypes.ArgumentError):
                self.click_through = False
            self.refresh()
            window.deiconify()
            window.update_idletasks()
            # Tk can recreate wrapper attributes when mapping. Verify again.
            if self.click_through:
                self.click_through = own_windows_style(window)
                self.refresh()
            return self.click_through
        except Exception:
            self.hide()
            raise

    def refresh(self):
        if self.window is None or self.text is None:
            return
        status = "Click-through • hide from main app" if self.click_through else "Topmost only • may intercept clicks"
        area = primary_area(self.root)
        text = "\n".join((*overlay_lines(self.party), status))
        key = (text, area, self.corner)
        if key == self._display_key:
            return
        self._display_key = key
        self.text.configure(text=text)
        self.window.update_idletasks()
        w, h = self.window.winfo_reqwidth(), self.window.winfo_reqheight()
        x, y = corner_position(area, (w, h), self.corner)
        self.window.geometry(f"{w}x{h}{x:+d}{y:+d}")

    def set_corner(self, corner):
        if corner not in ("top-right", "top-left", "bottom-right", "bottom-left"):
            raise ValueError("Invalid overlay position")
        self.corner = corner
        self.refresh()

    def hide(self):
        window, self.window = self.window, None
        self.text = None
        self.click_through = False
        self._display_key = None
        if window is not None:
            window.destroy()
