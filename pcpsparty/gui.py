"""Tk desktop demo with optional local microphone level test; no live voice services."""

import tkinter as tk
from pathlib import Path
import sys
from tkinter import ttk, simpledialog
from . import APP_NAME, OFFLINE_NOTICE
from .model import Party
from .controller import SDLDualSense, ControllerEdges
from .overlay import DesktopOverlay
from .auth import DISCONNECTED, open_official_signin
from .oauth import OAuthRejected
from .oauth_demo import CANCELLED, COMPLETE, LocalBrowserOAuthDemo
from .demo_session import DemoSession
from .speaker_test import play_test_tone
from .tray import WindowsTray
from .mic_dialog import MicDiagnosticWindow
from .mic_meter import WindowsMicMeter


class PartyWindow:
    def __init__(self, root: tk.Tk, party: Party | None = None, *, mic_factory=None, speaker_player=None) -> None:
        self.root, self.party = root, party or Party()
        root.title(f"{APP_NAME} | Offline prototype")
        icons = Path(__file__).resolve().parent.parent / "assets" / "icons"
        try:
            if sys.platform == "win32":
                root.iconbitmap(str(icons / "squaddock.ico"))
            else:
                self.window_icon = tk.PhotoImage(file=str(icons / "squaddock-512.png"))
                root.iconphoto(True, self.window_icon)
        except (tk.TclError, OSError):
            # A missing/unsupported icon must not prevent the window opening.
            pass
        root.geometry("900x780")
        root.minsize(630, 400)
        root.columnconfigure(0, weight=1)
        root.rowconfigure(2, weight=1)
        self.status = tk.StringVar(value="Not in a demo room")
        self.voice = tk.StringVar()
        self.mic_mode = tk.StringVar(value=self.party.mic_mode)
        self.error = tk.StringVar()
        self.controller = None
        self.controller_edges = ControllerEdges()
        self.controller_status = tk.StringVar(value="Controller input disabled")
        self.controller_ptt = tk.BooleanVar(value=False)
        self.controller_timer = None
        self.overlay = DesktopOverlay(root, self.party)
        self.tray = None
        self.browser_demo = None
        self.demo_timer = None
        self.demo_session = DemoSession()
        self.demo_session_timer = None
        self.speaker_player = speaker_player
        self.exiting = False
        self.mic_diagnostic = None
        self.mic_factory = mic_factory if mic_factory is not None else WindowsMicMeter
        self.mic_supported = sys.platform == "win32" or mic_factory is not None
        self.icon_path = icons / "squaddock.ico"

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
        ttk.Button(right, text="Local microphone test", command=self.open_local_mic).grid(
            row=6, column=0, sticky="ew", pady=2)
        self.speaker_button = ttk.Button(right, text="Play local test tone", command=self.test_speaker,
                                         state="normal" if sys.platform == "win32" or speaker_player is not None else "disabled")
        self.speaker_button.grid(row=7, column=0, sticky="ew", pady=2)
        ttk.Label(root, textvariable=self.error, foreground="#B00020",
                  padding=(12, 2)).grid(row=3, column=0, sticky="w")
        ttk.Label(root, text="Open Mic is default in joined demo rooms. Mute or leave to stop the indicator. PTT is optional; Esc releases it.",
                  padding=(12, 6), wraplength=650).grid(row=4, column=0, sticky="w")

        controls = ttk.LabelFrame(root, text="Optional DualSense input — foreground only", padding=8)
        controls.grid(row=5, column=0, sticky="ew", padx=12, pady=(0, 8))
        ttk.Button(controls, text="Enable / select controller", command=self.enable_controller).grid(row=0, column=0, padx=4)
        ttk.Button(controls, text="Disable", command=self.disable_controller).grid(row=0, column=1, padx=4)
        self.controller_ptt_check = ttk.Checkbutton(controls, text="R1 for PTT (optional)", variable=self.controller_ptt,
                                                   command=self.reset_controller_edges, state="disabled")
        self.controller_ptt_check.grid(row=0, column=2, padx=4)
        ttk.Label(controls, textvariable=self.controller_status, wraplength=680).grid(
            row=1, column=0, columnspan=3, sticky="w", pady=(5, 0))

        overlay_controls = ttk.LabelFrame(root, text="Optional desktop overlay (offline)", padding=8)
        overlay_controls.grid(row=6, column=0, sticky="ew", padx=12, pady=(0, 8))
        self.overlay_button = ttk.Button(overlay_controls, text="Show overlay", command=self.toggle_overlay)
        self.overlay_button.grid(row=0, column=0, padx=4)
        self.overlay_corner = tk.StringVar(value="top-right")
        corners = ttk.Combobox(overlay_controls, textvariable=self.overlay_corner,
                               values=("top-right", "top-left", "bottom-right", "bottom-left"),
                               state="readonly", width=14)
        corners.grid(row=0, column=1, padx=4)
        corners.bind("<<ComboboxSelected>>", lambda _e: self.overlay.set_corner(self.overlay_corner.get()))
        self.overlay_status = tk.StringVar(value="Hidden • borderless/windowed games only")
        ttk.Label(overlay_controls, textvariable=self.overlay_status, wraplength=480).grid(row=0, column=2, sticky="w")

        account = ttk.LabelFrame(root, text="PlayStation account — not connected", padding=8)
        account.grid(row=7, column=0, sticky="ew", padx=12, pady=(0, 8))
        account.columnconfigure(0, weight=1)
        ttk.Button(account, text="Open official account page (not connect)", command=self.browser_signin).grid(
            row=0, column=0, padx=4, sticky="w")
        self.account_status = tk.StringVar(value=DISCONNECTED)
        ttk.Label(account, textvariable=self.account_status, wraplength=820).grid(
            row=1, column=0, sticky="w", padx=4)
        mock_controls = ttk.Frame(account)
        mock_controls.grid(row=2, column=0, sticky="w", pady=(5, 0))
        ttk.Button(mock_controls, text="Start local OAuth demo", command=self.start_browser_demo).pack(side="left", padx=4)
        self.demo_copy = ttk.Button(mock_controls, text="Copy demo URL", command=self.copy_demo_url, state="disabled")
        self.demo_copy.pack(side="left", padx=4)
        self.demo_paste = ttk.Button(mock_controls, text="Paste demo callback", command=self.paste_demo_callback, state="disabled")
        self.demo_paste.pack(side="left", padx=4)
        self.demo_cancel = ttk.Button(mock_controls, text="Cancel demo", command=self.cancel_browser_demo, state="disabled")
        self.demo_cancel.pack(side="left", padx=4)
        self.demo_status = tk.StringVar(value="Local demo only: a real PSN integration still needs provider registration.")
        ttk.Label(account, textvariable=self.demo_status, wraplength=820).grid(
            row=3, column=0, sticky="w", padx=4)

        demo_session_row = ttk.Frame(account)
        demo_session_row.grid(row=4, column=0, sticky="w")
        self.demo_session_status = tk.StringVar(value="Local demo session: signed out")
        ttk.Label(demo_session_row, textvariable=self.demo_session_status).pack(side="left", padx=4)
        self.demo_confirm = ttk.Button(demo_session_row, text="Confirm demo account", command=self.confirm_demo_account, state="disabled")
        self.demo_confirm.pack(side="left", padx=4)
        self.demo_signout = ttk.Button(demo_session_row, text="Sign out demo", command=self.sign_out_demo, state="disabled")
        self.demo_signout.pack(side="left", padx=4)

        root.bind_all("<ButtonRelease-1>", self.release, add="+")
        root.bind_all("<FocusOut>", self.on_focus_lost, add="+")
        root.bind("<Escape>", self.release)
        root.bind("<Unmap>", self._main_unmap, add="+")
        root.protocol("WM_DELETE_WINDOW", self.close)
        menu = tk.Menu(root)
        file_menu = tk.Menu(menu, tearoff=False)
        file_menu.add_command(label="Exit", command=self.exit_app)
        menu.add_cascade(label="File", menu=file_menu)
        root.config(menu=menu)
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
            self._close_mic()
            if self.exiting:
                return
            self.reset_controller_edges()
            self.run(lambda: self.party.join(self.party.create(name)))

    def join(self) -> None:
        name = self.selected()
        if name is None:
            self.error.set("Choose a demo room.")
        else:
            self._close_mic()
            if self.exiting:
                return
            self.reset_controller_edges()
            self.run(lambda: self.party.join(name))

    def leave(self) -> None:
        self._close_mic()
        if self.exiting:
            return
        self.reset_controller_edges()
        self.run(self.party.leave)

    def send(self) -> None:
        def action():
            self.party.send(self.entry.get())
            self.entry.delete(0, tk.END)
        self.run(action)

    def toggle_mute(self) -> None:
        self.run(self.party.toggle_mute)

    def change_mode(self) -> None:
        self.reset_controller_edges()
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
        self.reset_controller_edges()
        self.refresh_voice()

    def reset_controller_edges(self):
        self.controller_edges.reset(self.party)
        self.refresh_voice()

    def enable_controller(self):
        self.disable_controller()
        try:
            self.controller = SDLDualSense()
            devices = self.controller.devices()
            if not devices:
                raise RuntimeError("No SDL2 PS5 controller detected. Connect it, then select again.")
            labels = "\n".join(f"{i+1}: {d.name}" for i, d in enumerate(devices))
            index = simpledialog.askinteger("Select DualSense", "Choose a detected controller:\n"+labels,
                                            minvalue=1, maxvalue=len(devices), parent=self.root)
            if index is None:
                self.disable_controller()
                return
            self.controller.open(devices[index-1])
            mute = "mic button: local mute toggle" if self.controller.has_mute else "mic button unavailable in SDL mapping"
            ptt = "R1 optional" if self.controller.has_ptt else "R1 unavailable"
            self.controller_status.set(f"{mute}; {ptt}. Active only while this app has focus.")
            self.controller_ptt_check.configure(state="normal" if self.controller.has_ptt else "disabled")
            self.reset_controller_edges()
            self.controller_timer = self.root.after(40, self.poll_controller)
        except RuntimeError as exc:
            self.disable_controller()
            self.controller_status.set(str(exc))

    def poll_controller(self):
        self.controller_timer = None
        if not self.controller:
            return
        buttons = self.controller.poll()
        if buttons is None:
            self.disable_controller()
            self.controller_status.set("Controller disconnected. Select it again to enable input.")
            return
        self.controller_edges.update(
            self.party, active=self.root.focus_displayof() is not None,
            mute_down=buttons[0], ptt_down=buttons[1],
            ptt_enabled=self.controller_ptt.get())
        self.refresh_voice()
        if not self.exiting:
            self.controller_timer = self.root.after(40, self.poll_controller)

    def disable_controller(self):
        if self.controller_timer is not None:
            self.root.after_cancel(self.controller_timer)
            self.controller_timer = None
        self.reset_controller_edges()
        if self.controller:
            self.controller.close()
            self.controller = None
        self.controller_ptt.set(False)
        self.controller_ptt_check.configure(state="disabled")
        self.controller_status.set("Controller input disabled")

    def browser_signin(self, opener=None):
        try:
            opened = open_official_signin(opener)
        except (OSError, RuntimeError):
            opened = False
        prefix = "Official account page opened. " if opened else "Could not open browser. "
        self.account_status.set(prefix + DISCONNECTED)

    def _demo_buttons(self, enabled):
        for button in (self.demo_copy, self.demo_paste, self.demo_cancel):
            button.configure(state="normal" if enabled else "disabled")

    def start_browser_demo(self, opener=None):
        self.sign_out_demo()
        try:
            self.browser_demo = LocalBrowserOAuthDemo(approved_mock=True)
        except (OSError, OAuthRejected):
            self.demo_status.set("Local demo unavailable — no PSN session")
            self._demo_buttons(False)
            return
        self._demo_buttons(True)
        if self.browser_demo.open(opener):
            self.demo_status.set(self.browser_demo.status)
        else:
            self.demo_status.set("Browser unavailable. Use Copy demo URL; local demo only.")
        self.demo_timer = self.root.after(150, self._poll_browser_demo)

    def copy_demo_url(self):
        flow = self.browser_demo
        if flow is None or not flow.pending:
            return
        try:
            self.root.clipboard_clear()
            self.root.clipboard_append(flow.browser_url)
            self.demo_status.set("Local demo URL copied. Open it in your browser.")
        except tk.TclError:
            self.demo_status.set("Could not copy local demo URL.")

    def paste_demo_callback(self):
        flow = self.browser_demo
        if flow is None or not flow.pending:
            return
        value = simpledialog.askstring(
            "Local mock callback only",
            "Paste this local demo's exact loopback callback URL, not a PlayStation or other login URL.",
            parent=self.root,
        )
        if value is None or flow is not self.browser_demo:
            return
        try:
            self.demo_status.set(flow.complete_manual(value))
        except OAuthRejected:
            self.demo_status.set("Only the current local demo callback is accepted.")

    def _poll_browser_demo(self):
        self.demo_timer = None
        flow = self.browser_demo
        if flow is None:
            return
        if flow.pending:
            self.demo_timer = self.root.after(150, self._poll_browser_demo)
            return
        status = flow.status
        self.demo_status.set(status)
        self._stop_browser_demo()
        if status == COMPLETE:
            self.demo_session.authorize()
            self._refresh_demo_session()

    def _stop_browser_demo(self):
        if self.demo_timer is not None:
            self.root.after_cancel(self.demo_timer)
            self.demo_timer = None
        flow, self.browser_demo = self.browser_demo, None
        if flow is not None:
            flow.close()
        self._demo_buttons(False)

    def cancel_browser_demo(self):
        self.sign_out_demo()
        self.demo_status.set(CANCELLED)

    def _refresh_demo_session(self):
        if self.demo_session_timer is not None:
            self.root.after_cancel(self.demo_session_timer)
            self.demo_session_timer = None
        state = self.demo_session.state
        labels = {
            "confirm": "Local demo: confirm synthetic account only",
            "signed-in": "Local demo account confirmed (no PSN session)",
            "expired": "Local demo session expired",
            "signed-out": "Local demo session: signed out",
        }
        self.demo_session_status.set(labels[state])
        self.demo_confirm.configure(state="normal" if state == "confirm" else "disabled")
        self.demo_signout.configure(state="normal" if state in ("confirm", "signed-in") else "disabled")
        if state in ("confirm", "signed-in"):
            self.demo_session_timer = self.root.after(500, self._refresh_demo_session)

    def confirm_demo_account(self):
        self.demo_session.confirm()
        self._refresh_demo_session()

    def sign_out_demo(self):
        self._stop_browser_demo()
        self.demo_session.sign_out()
        self._refresh_demo_session()

    def test_speaker(self):
        self.error.set("")
        try:
            play_test_tone(self.speaker_player)
        except (ImportError, OSError, RuntimeError):
            self.error.set("Local speaker test unavailable. Check Windows output device.")

    def toggle_overlay(self):
        if self.overlay.visible:
            self.overlay.hide()
            self.overlay_button.configure(text="Show overlay")
            self.overlay_status.set("Hidden • borderless/windowed games only")
        else:
            try:
                click = self.overlay.show()
            except (tk.TclError, RuntimeError) as exc:
                self.overlay_status.set("Overlay unavailable; main app unchanged")
                return
            self.overlay_button.configure(text="Hide overlay")
            self.overlay_status.set("Visible • click-through" if click else "Visible • not click-through; hide to avoid intercepting clicks")

    def open_local_mic(self):
        if self.mic_diagnostic is not None:
            self.mic_diagnostic.window.deiconify()
            self.mic_diagnostic.window.lift()
            return
        self.mic_diagnostic = MicDiagnosticWindow(
            self.root, factory=self.mic_factory, supported=self.mic_supported,
            can_start=lambda: not self.party.muted,
            on_close=lambda: setattr(self, "mic_diagnostic", None),
            fatal=self.exit_app,
        )

    def _close_mic(self):
        diagnostic, self.mic_diagnostic = self.mic_diagnostic, None
        if diagnostic is not None:
            diagnostic.close()

    def _main_unmap(self, event):
        if event.widget is self.root:
            self._close_mic()

    def close(self):
        self._close_mic()
        if self.exiting:
            return
        if sys.platform != "win32":
            self.exit_app()
            return
        if self.exiting:
            return
        self.on_focus_lost()
        try:
            if self.tray is None:
                self.tray = WindowsTray(self.root, self.icon_path, self.restore_window, self.exit_app)
            if not self.tray.show():
                raise OSError("Tray icon unavailable")
        except (OSError, RuntimeError, AttributeError):
            # Leave a recoverable taskbar window if Explorer cannot register the icon.
            self.root.iconify()
            return
        if self.overlay.visible and not self.overlay.click_through:
            self.toggle_overlay()
        self.root.withdraw()

    def restore_window(self):
        if self.exiting:
            return
        self.root.deiconify()
        self.root.lift()
        self.root.focus_force()

    def exit_app(self):
        if self.exiting:
            return
        self.exiting = True
        self._close_mic()
        self.sign_out_demo()
        if self.tray is not None:
            self.tray.close()
            self.tray = None
        self.overlay.hide()
        self.disable_controller()
        self.party.focus_lost()
        self.root.destroy()

    def refresh_voice(self) -> None:
        if self.mic_diagnostic is not None:
            self.mic_diagnostic.update_mute()
        if self.exiting:
            return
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
        self.overlay.refresh()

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
