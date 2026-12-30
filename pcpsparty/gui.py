"""Tk desktop demo. It does not initialize any audio or network device."""

import tkinter as tk
from tkinter import ttk, simpledialog
from . import OFFLINE_NOTICE
from .model import Party


class PartyWindow:
    def __init__(self, root: tk.Tk, party: Party | None = None) -> None:
        self.root, self.party = root, party or Party()
        root.title("PcPSParty | Offline prototype")
        root.geometry("820x540")
        root.minsize(630, 400)
        root.columnconfigure(0, weight=1)
        root.rowconfigure(2, weight=1)
        self.status = tk.StringVar(value="Not in a demo room")
        self.voice = tk.StringVar()
        self.mic_mode = tk.StringVar(value=self.party.mic_mode)
        self.error = tk.StringVar()

        banner = tk.Label(root, text=OFFLINE_NOTICE, anchor="w", padx=12,
                          pady=10, bg="#184268", fg="white",
                          font=("TkDefaultFont", 11, "bold"), wraplength=560)
        banner.grid(row=0, column=0, sticky="ew")
        ttk.Label(root, textvariable=self.status, padding=(12, 8)).grid(
            row=1, column=0, sticky="w")
        body = ttk.Frame(root, padding=12)
        body.grid(row=2, column=0, sticky="nsew")
        body.columnconfigure(1, weight=1)
        body.rowconfigure(0, weight=1)

        left = ttk.LabelFrame(body, text="Simulated rooms", padding=8)
        left.grid(row=0, column=0, sticky="ns", padx=(0, 10))
        left.rowconfigure(0, weight=1)
        self.rooms = tk.Listbox(left, height=8, width=22, exportselection=False)
        self.rooms.grid(row=0, column=0, sticky="nsew")
        self.rooms.bind("<Double-Button-1>", lambda _e: self.join())
        ttk.Button(left, text="Join selected", command=self.join).grid(
            row=1, column=0, sticky="ew", pady=(6, 2))
        ttk.Button(left, text="Create demo room", command=self.create).grid(
            row=2, column=0, sticky="ew", pady=2)
        ttk.Button(left, text="Leave room", command=self.leave).grid(
            row=3, column=0, sticky="ew", pady=2)

        center = ttk.LabelFrame(body, text="Local conversation", padding=8)
        center.grid(row=0, column=1, sticky="nsew")
        center.columnconfigure(0, weight=1)
        center.rowconfigure(0, weight=1)
        self.messages = tk.Text(center, width=30, wrap="word", state="disabled")
        self.messages.grid(row=0, column=0, columnspan=2, sticky="nsew")
        self.entry = ttk.Entry(center)
        self.entry.grid(row=1, column=0, sticky="ew", pady=(8, 0))
        self.entry.bind("<Return>", lambda _e: self.send())
        self.send_button = ttk.Button(center, text="Send locally", command=self.send)
        self.send_button.grid(row=1, column=1, padx=(5, 0), pady=(8, 0))

        right = ttk.LabelFrame(body, text="Local & simulated peers", padding=8)
        right.grid(row=0, column=2, sticky="ns", padx=(10, 0))
        right.rowconfigure(0, weight=1)
        self.roster = tk.Listbox(right, height=8, width=20, takefocus=False)
        self.roster.grid(row=0, column=0, sticky="nsew")
        self.mute = ttk.Button(right, text="Mute demo", command=self.toggle_mute)
        self.mute.grid(row=1, column=0, sticky="ew", pady=(6, 2))
        ttk.Radiobutton(right, text="Open Mic (demo)", variable=self.mic_mode,
                        value="open", command=self.change_mode).grid(
            row=2, column=0, sticky="w")
        ttk.Radiobutton(right, text="Push to Talk", variable=self.mic_mode,
                        value="ptt", command=self.change_mode).grid(
            row=3, column=0, sticky="w")
        self.ptt = ttk.Button(right, text="Hold to simulate PTT")
        self.ptt.grid(row=4, column=0, sticky="ew", pady=2)
        self.ptt.bind("<ButtonPress-1>", self.press)
        self.ptt.bind("<KeyPress-space>", self.press)
        self.ptt.bind("<KeyRelease-space>", self.release)
        self.ptt.bind("<Leave>", self.release)
        ttk.Label(right, textvariable=self.voice, wraplength=155).grid(
            row=5, column=0, sticky="w", pady=6)
        ttk.Label(root, textvariable=self.error, foreground="#B00020",
                  padding=(12, 2)).grid(row=3, column=0, sticky="w")
        ttk.Label(root, text="Open Mic is default in joined demo rooms. Mute or leave to stop the indicator. PTT is optional; Esc releases it.",
                  padding=(12, 6), wraplength=650).grid(row=4, column=0, sticky="w")

        root.bind_all("<ButtonRelease-1>", self.release, add="+")
        root.bind_all("<FocusOut>", self.on_focus_lost, add="+")
        root.bind("<Escape>", self.release)
        root.protocol("WM_DELETE_WINDOW", self.close)
        self.refresh()

    def selected(self) -> str | None:
        ix = self.rooms.curselection()
        return self.rooms.get(ix[0]) if ix else None

    def run(self, action) -> None:
        self.error.set("")
        try:
            action()
        except ValueError as exc:
            self.error.set(str(exc))
        self.refresh()

    def create(self) -> None:
        name = simpledialog.askstring("Create local room", "Demo room name:", parent=self.root)
        if name is not None:
            self.run(lambda: self.party.join(self.party.create(name)))

    def join(self) -> None:
        name = self.selected()
        if name is None:
            self.error.set("Choose a demo room.")
        else:
            self.run(lambda: self.party.join(name))

    def leave(self) -> None:
        self.run(self.party.leave)

    def send(self) -> None:
        def action():
            self.party.send(self.entry.get())
            self.entry.delete(0, tk.END)
        self.run(action)

    def toggle_mute(self) -> None:
        self.run(self.party.toggle_mute)

    def change_mode(self) -> None:
        self.run(lambda: self.party.select_mic_mode(self.mic_mode.get()))

    def press(self, _event=None):
        self.party.press_ptt()
        self.refresh_voice()
        return "break"

    def release(self, _event=None):
        self.party.release_ptt()
        self.refresh_voice()

    def on_focus_lost(self, _event=None):
        self.party.focus_lost()
        self.refresh_voice()

    def close(self):
        self.party.focus_lost()
        self.root.destroy()

    def refresh_voice(self) -> None:
        if not self.party.room:
            description = "Join a demo room"
        elif self.party.muted:
            description = "Demo muted"
        elif self.party.mic_mode == "open":
            description = "Open Mic active (simulated; no audio)"
        elif self.party.ptt_held:
            description = "PTT held (simulated; no audio)"
        else:
            description = "PTT idle (no audio)"
        self.voice.set(description)
        self.mute.configure(text="Unmute demo" if self.party.muted else "Mute demo")
        self.ptt.configure(state="normal" if self.party.room and not self.party.muted
                           and self.party.mic_mode == "ptt" else "disabled")

    def refresh(self) -> None:
        selection = self.selected() or self.party.current
        self.rooms.delete(0, tk.END)
        for i, name in enumerate(self.party.rooms):
            self.rooms.insert(tk.END, name)
            if name == selection:
                self.rooms.selection_set(i)
        self.roster.delete(0, tk.END)
        for peer in self.party.participants:
            self.roster.insert(tk.END, peer)
        self.status.set(f"Demo room: {self.party.current}" if self.party.room else "Not in a demo room")
        self.messages.configure(state="normal")
        self.messages.delete("1.0", tk.END)
        if self.party.room:
            for msg in self.party.room.messages:
                self.messages.insert(tk.END, f"{msg.author}: {msg.text}\n")
        else:
            self.messages.insert(tk.END, "Select a simulated room. All messages stay local.")
        self.messages.see(tk.END)
        self.messages.configure(state="disabled")
        self.entry.configure(state="normal" if self.party.room else "disabled")
        self.send_button.configure(state="normal" if self.party.room else "disabled")
        self.refresh_voice()
