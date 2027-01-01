"""Small Tk widgets for the desktop layout. Presentation only."""

import tkinter as tk
from tkinter import ttk

# Palette: SquadDock brand navy (#184268) with a Teams-style indigo accent.
NAV_BG = "#10253a"
NAV_FG = "#e8eef6"
NAV_MUTED = "#9fb3c8"
HEADER_BG = "#184268"
ACCENT = "#5b5fc7"
CONTENT_BG = "#f5f7fa"
SIDE_BG = "#eaeff5"
LIVE_GREEN = "#13703b"   # >= 4.5:1 on SIDE_BG and CONTENT_BG (old #1a8f4d was 3.6:1)
FOCUS = "#1b2733"        # visible focus ring on light surfaces
NOTICE_BG = "#fff1c7"    # unavailable banner; TEXT on it is > 10:1
TEXT = "#1b2733"
MUTED_TEXT = "#4a5a6a"   # >= 4.5:1 on CONTENT_BG and SIDE_BG


def draw_avatar(canvas: tk.Canvas, text: str, color: str, *, live: bool = False,
                size: int = 36) -> None:
    """Round avatar with an initials fallback; a green ring only when ``live``."""
    canvas.delete("all")
    pad = 3
    if live:
        canvas.create_oval(1, 1, size - 1, size - 1, outline=LIVE_GREEN, width=3)
    canvas.create_oval(pad, pad, size - pad, size - pad, fill=color, outline=color)
    canvas.create_text(size // 2, size // 2, text=text, fill="#ffffff",
                       font=("TkDefaultFont", 10, "bold"))


class ScrollFrame(ttk.Frame):
    """Vertically scrollable container; put children in ``.body``."""

    def __init__(self, parent):
        super().__init__(parent)
        self.columnconfigure(0, weight=1)
        self.rowconfigure(0, weight=1)
        self.canvas = tk.Canvas(self, highlightthickness=0, bg=CONTENT_BG)
        bar = ttk.Scrollbar(self, orient="vertical", command=self.canvas.yview)
        self.canvas.configure(yscrollcommand=bar.set)
        self.canvas.grid(row=0, column=0, sticky="nsew")
        bar.grid(row=0, column=1, sticky="ns")
        self.horizontal = ttk.Scrollbar(self, orient="horizontal", command=self.canvas.xview)
        self.canvas.configure(xscrollcommand=self.horizontal.set)
        self.body = ttk.Frame(self.canvas, padding=(0, 0, 6, 0))
        self._win = self.canvas.create_window((0, 0), window=self.body, anchor="nw")
        self.body.bind("<Configure>", self._resize_body)
        self.canvas.bind("<Configure>", self._resize_canvas)
        self.canvas.bind_all("<MouseWheel>", self._wheel, add="+")
        self.canvas.bind_all("<Button-4>", self._wheel, add="+")
        self.canvas.bind_all("<Button-5>", self._wheel, add="+")

    def _resize_body(self, _event=None):
        self._fit_width()
        self.canvas.configure(scrollregion=self.canvas.bbox("all"))

    def _resize_canvas(self, event):
        self._fit_width()

    def _fit_width(self):
        # Keep every action reachable even with large Windows system fonts.
        width = self.canvas.winfo_width()
        needed = self.body.winfo_reqwidth()
        # A zero width lets Tk track the body's natural size as fonts and
        # child requests settle, even if the canvas itself never resizes.
        self.canvas.itemconfigure(self._win, width=0 if needed >= width else width)
        if needed > width:
            self.horizontal.grid(row=1, column=0, sticky="ew")
        else:
            self.horizontal.grid_remove()

    def reveal(self, widget):
        left = widget.winfo_rootx() - self.body.winfo_rootx()
        right = left + widget.winfo_width()
        x = self.canvas.canvasx(0)
        width = self.canvas.winfo_width()
        if left < x or right > x + width:
            target = left - 4 if left < x else right - width + 4
            self.canvas.xview_moveto(target / max(1, self.body.winfo_width()))
        top = widget.winfo_rooty() - self.body.winfo_rooty()
        bottom = top + widget.winfo_height()
        start = self.canvas.canvasy(0)
        height = self.canvas.winfo_height()
        if top < start or bottom > start + height:
            target = top - 4 if top < start else bottom - height + 4
            self.canvas.yview_moveto(target / max(1, self.body.winfo_height()))

    def _wheel(self, event):
        try:
            under = self.winfo_containing(event.x_root, event.y_root)
        except (tk.TclError, KeyError):
            return
        if under is None or not str(under).startswith(str(self) + "."):
            return
        if self.body.winfo_reqheight() <= self.canvas.winfo_height():
            return
        step = -1 if (event.num == 4 or getattr(event, "delta", 0) > 0) else 1
        self.canvas.yview_scroll(step, "units")
