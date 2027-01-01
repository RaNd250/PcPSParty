"""Opt-in desktop overlay showing the live party; no game interaction,
hooks, audio or capture. Header lines come from the bridge status snapshot;
member rows show nickname, talking/muted state and, when the friends list
supplied one, the member's PSN avatar (Pillow decodes it; without Pillow or
when the fetch failed, an initials chip stands in)."""

import ctypes
import os

WS_EX_TRANSPARENT = 0x20
WS_EX_TOOLWINDOW = 0x80
WS_EX_LAYERED = 0x80000
WS_EX_NOACTIVATE = 0x08000000
REQUIRED_STYLE = WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE

AVATAR_SIZE = 28  # square pixels for the decoded avatar image
_CHIP_COLORS = ("#3d5a80", "#5a3d80", "#803d5a", "#3d805a",
                "#80693d", "#4a3d80", "#80493d", "#3d8079")


def overlay_lines(state: dict | None) -> list[str]:
    """Header lines from a parsed bridge status snapshot (None: no bridge).

    Pure display text; the microphone label reflects the reported session
    state, never speech.
    """
    if not state or not state.get("signed_in"):
        return ["Signed out — sign in with a code"]
    party = state.get("party")
    if not party:
        return ["Signed in — not in a party"]
    party_id = party.get("party_id") or "?"
    lines = [f"Party {party_id} — {party.get('stage', '?')}"]
    if state.get("microphone_enabled"):
        lines.append("Your mic: muted" if party.get("microphone_muted")
                     else "Your mic: open")
    return lines


def member_label(member: dict) -> tuple[str, str]:
    """(display name, state marker) for one party member dict."""
    name = str(member.get("online_id") or "").strip() or "(unknown)"
    if member.get("you"):
        name += " (you)"
    if member.get("talking"):
        return name, "talking"
    if member.get("muted"):
        return name, "muted"
    return name, ""


def initials(member: dict) -> tuple[str, str]:
    """(initials chip text, background color) for a member without an avatar."""
    name = str(member.get("online_id") or "?").strip() or "?"
    text = name[0].upper()
    try:
        seed = int(str(member.get("account_id") or name))
    except ValueError:
        seed = sum(name.encode("utf-8", "replace"))
    return text, _CHIP_COLORS[seed % len(_CHIP_COLORS)]


def decode_avatar(data: bytes | None, master):
    """Pillow-decoded Tk image for avatar bytes, or None when not possible.

    Bytes come from the PSN friends list via the bridge; they are shown in
    memory only, never written to disk. Any decode problem (corrupt data,
    unsupported format, Pillow missing) degrades to the initials chip.
    """
    if not data:
        return None
    try:
        from io import BytesIO
        from PIL import Image, ImageTk
    except ImportError:
        return None
    try:
        image = Image.open(BytesIO(data))
        image.load()
        image = image.convert("RGBA").resize((AVATAR_SIZE, AVATAR_SIZE))
        return ImageTk.PhotoImage(image, master=master)
    except Exception:
        return None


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
    """Own-window, opt-in overlay. User controls it from the main app.

    ``provider`` is a zero-argument callable returning ``(state, members)``:
    the parsed bridge status snapshot (or None) and the party member dicts
    (each optionally carrying ``avatar_bytes``). The overlay only reads
    through it; refreshing is idempotent and cheap when nothing changed.
    """

    def __init__(self, root, provider):
        self.root, self._provider = root, provider
        self.window = None
        self.text = None
        self.members_frame = None
        self.click_through = False
        self.corner = "top-right"
        self._display_key = None
        self._member_key = None
        self._photos: dict[str, object] = {}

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
                                 justify="left", anchor="w", padx=13, pady=(10, 4),
                                 font=("TkDefaultFont", 10), wraplength=325)
            self.text.pack(fill="x")
            self.members_frame = tk.Frame(window, bg="#17222f")
            self.members_frame.pack(fill="x", padx=9, pady=(0, 8))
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

    def _render_members(self, members):
        import tkinter as tk
        for child in self.members_frame.winfo_children():
            child.destroy()
        for member in members:
            if not isinstance(member, dict):
                continue
            row = tk.Frame(self.members_frame, bg="#17222f")
            row.pack(fill="x", pady=1)
            account_id = str(member.get("account_id") or "")
            photo = None
            if account_id and account_id in self._photos:
                photo = self._photos[account_id]
            elif account_id:
                # Decode once per member; a None result (no bytes, bad data)
                # is cached so the chip path stays stable across refreshes.
                photo = decode_avatar(member.get("avatar_bytes"), self.root)
                self._photos[account_id] = photo
            if photo is not None:
                chip = tk.Label(row, image=photo, bg="#17222f", bd=0)
            else:
                text, color = initials(member)
                chip = tk.Label(row, text=text, bg=color, fg="#f4f8ff",
                                width=3, font=("TkDefaultFont", 11, "bold"))
            chip.pack(side="left", padx=(0, 7))
            name, marker = member_label(member)
            name_label = tk.Label(row, text=name, bg="#17222f", fg="#f4f8ff",
                                  anchor="w", font=("TkDefaultFont", 10))
            name_label.pack(side="left")
            if marker:
                color = "#7fd186" if marker == "talking" else "#9aa7b4"
                tk.Label(row, text=marker, bg="#17222f", fg=color,
                         font=("TkDefaultFont", 9)).pack(side="left", padx=(6, 0))

    def refresh(self):
        if self.window is None or self.text is None:
            return
        status = "Click-through • hide from main app" if self.click_through else "Topmost only • may intercept clicks"
        area = primary_area(self.root)
        try:
            state, members = self._provider()
        except Exception:
            state, members = None, []
        lines = overlay_lines(state)
        text = "\n".join((*lines, status))
        member_key = tuple(
            (str(m.get("account_id", "")), str(m.get("online_id", "")),
             bool(m.get("you")), bool(m.get("talking")), bool(m.get("muted")),
             bool(m.get("avatar_bytes")))
            for m in members if isinstance(m, dict))
        key = (text, area, self.corner)
        if key != self._display_key:
            self._display_key = key
            self.text.configure(text=text)
        if member_key != self._member_key:
            self._member_key = member_key
            self._render_members(members)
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
        self.members_frame = None
        self.click_through = False
        self._display_key = None
        self._member_key = None
        self._photos = {}
        if window is not None:
            window.destroy()