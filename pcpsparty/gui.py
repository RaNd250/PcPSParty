"""Tk desktop demo with optional local microphone level test; no live voice services."""

import queue
import threading
import tkinter as tk
from pathlib import Path
import sys
from tkinter import ttk, simpledialog
from . import APP_NAME, OFFLINE_NOTICE
from . import squadbridge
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
from .party_audio import (
    CapturePump, PartyAudioUnavailable, SpeakerSink,
    WindowsMicCaptureBackend, WindowsSpeakerBackend,
)


class PartyWindow:
    def __init__(self, root: tk.Tk, party: Party | None = None, *, mic_factory=None,
                 speaker_player=None, party_capture_factory=None,
                 party_speaker_factory=None) -> None:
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
        # Party voice sessions are explicit and injectable for offline tests;
        # without a factory (non-Windows) capture/speaker stay unavailable.
        self.party_capture_factory = (
            party_capture_factory if party_capture_factory is not None
            else (WindowsMicCaptureBackend if sys.platform == "win32" else None))
        self.party_speaker_factory = (
            party_speaker_factory if party_speaker_factory is not None
            else (WindowsSpeakerBackend if sys.platform == "win32" else None))
        self.party_capture = None   # CapturePump while a session runs
        self.party_speaker = None   # SpeakerSink while a session runs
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

        party_frame = ttk.LabelFrame(
            root, text="Party — research (native bridge; voice on Windows)", padding=8)
        party_frame.grid(row=8, column=0, sticky="ew", padx=12, pady=(0, 8))
        party_frame.columnconfigure(0, weight=1)
        npsso_row = ttk.Frame(party_frame)
        npsso_row.grid(row=0, column=0, sticky="ew")
        ttk.Label(npsso_row, text="NPSSO:").pack(side="left")
        self.party_npsso = tk.Entry(npsso_row, show="\u2022", width=48)
        self.party_npsso.pack(side="left", padx=4)
        self.party_signin = ttk.Button(npsso_row, text="Sign in",
                                       command=self.party_sign_in, state="disabled")
        self.party_signin.pack(side="left", padx=4)
        self.party_signout = ttk.Button(npsso_row, text="Sign out",
                                        command=self.party_sign_out, state="disabled")
        self.party_signout.pack(side="left", padx=4)
        join_row = ttk.Frame(party_frame)
        join_row.grid(row=1, column=0, sticky="ew", pady=(6, 0))
        ttk.Label(join_row, text="Party ID:").pack(side="left")
        self.party_id = ttk.Entry(join_row, width=16)
        self.party_id.pack(side="left", padx=4)
        self.party_bridge_only = tk.BooleanVar(value=True)
        ttk.Checkbutton(join_row, text="bridge only (no direct peer links)",
                        variable=self.party_bridge_only).pack(side="left", padx=4)
        self.party_join = ttk.Button(join_row, text="Join party",
                                     command=self.party_join_clicked, state="disabled")
        self.party_join.pack(side="left", padx=4)
        self.party_leave = ttk.Button(join_row, text="Leave",
                                      command=self.party_leave_clicked, state="disabled")
        self.party_leave.pack(side="left", padx=4)
        mic_row = ttk.Frame(party_frame)
        mic_row.grid(row=2, column=0, sticky="ew", pady=(6, 0))
        self.party_mic = ttk.Button(mic_row, text="Enable mic",
                                    command=self.party_enable_mic, state="disabled")
        self.party_mic.pack(side="left", padx=4)
        self.party_mute = ttk.Button(mic_row, text="Mute",
                                     command=self.party_mute_clicked, state="disabled")
        self.party_mute.pack(side="left", padx=4)
        self.party_silence = ttk.Button(
            mic_row, text="Send 20 ms silence frame",
            command=self.party_send_silence, state="disabled")
        self.party_silence.pack(side="left", padx=4)
        self.party_speaker_button = ttk.Button(
            mic_row, text="Party speaker: off",
            command=self.party_speaker_clicked, state="disabled")
        self.party_speaker_button.pack(side="left", padx=4)
        self.party_status = tk.StringVar(value="Native bridge not loaded")
        ttk.Label(party_frame, textvariable=self.party_status,
                  wraplength=820).grid(row=3, column=0, sticky="w", padx=4, pady=(6, 0))
        self.party_audio_status = tk.StringVar(value="capture off • speaker off")
        ttk.Label(party_frame, textvariable=self.party_audio_status,
                  wraplength=820).grid(row=4, column=0, sticky="w", padx=4, pady=(2, 0))
        ttk.Label(
            party_frame,
            text="Research build: paste an NPSSO from playstation.net (Sign-in Security "
                 "\u2192 Generate). It is held in memory only, never logged or saved. "
                 "Not a Sony-sanctioned integration. Microphone capture runs only "
                 "after Enable mic and stops on Mute/Leave; party audio plays only "
                 "while the speaker is on.",
            wraplength=820).grid(row=5, column=0, sticky="w", padx=4, pady=(2, 0))
        self.party_bridge = None
        self.party_busy = False
        self.party_note = ""
        self.party_last_status = None
        self.party_events: "queue.Queue[tuple]" = queue.Queue()
        self.party_timer = None
        if getattr(sys, "frozen", False):
            # Packaged QA client must never solicit account tokens or load the
            # research native transport, even if an external library exists.
            party_frame.grid_remove()
            ttk.Label(root, text="Windows QA: live Party is unavailable.",
                      padding=(12, 4)).grid(row=8, column=0, sticky="w")
        else:
            self._load_party_bridge()
            self.party_timer = self.root.after(300, self._poll_party)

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

    # --- Party (research): native squadbridge section -------------------
    # The section is fail-closed: without the native library every control
    # stays disabled and nothing simulates a bridge. Blocking bridge calls
    # run on a worker thread; native status callbacks arrive through a
    # queue drained by the Tk timer. Voice sessions (party_audio.py) are
    # explicit, stop synchronously on mute/leave/exit, and are always torn
    # down before the bridge closes so no frame is ever in flight.

    def _load_party_bridge(self):
        self.party_bridge, reason = squadbridge.load(
            on_status=lambda text: self.party_events.put(("status", text)),
            on_playback=self._party_playback)
        if self.party_bridge is None:
            self.party_status.set(f"Native bridge unavailable — {reason}")
            return
        self.party_status.set("Native bridge loaded. Sign in with an NPSSO to start.")

    def _party_playback(self, data: bytes) -> None:
        """Native playback thread -> speaker sink; never touches the bridge."""
        sink = self.party_speaker
        if sink is not None:
            sink.push(data)

    def _party_call(self, action, on_ok=None):
        if self.party_busy or self.party_bridge is None or self.exiting:
            return
        self.party_busy = True
        self.party_note = ""

        def worker():
            code = squadbridge.SB_ERR_INTERNAL
            try:
                result = action()
                code = squadbridge.SB_OK if result is None else result
            except Exception as exc:  # a bridge fault must not kill the app
                self.party_events.put(("error", f"{type(exc).__name__}: {exc}"))
                self.party_events.put(("code", code))
                return
            if code == squadbridge.SB_OK and on_ok is not None:
                try:
                    on_ok()  # local follow-up (e.g. start a voice session)
                except Exception as exc:
                    self.party_events.put(
                        ("error", f"follow-up failed — {type(exc).__name__}: {exc}"))
                    return
            self.party_events.put(("code", code))

        threading.Thread(target=worker, daemon=True).start()
        self._refresh_party_buttons()

    def _poll_party(self):
        self.party_timer = None
        if self.exiting:
            return
        try:
            while True:
                kind, value = self.party_events.get_nowait()
                if kind == "status":
                    parsed = squadbridge.parse_status(value)
                    self.party_last_status = parsed
                    self.party_note = ""
                elif kind == "code":
                    self.party_busy = False
                    if value != squadbridge.SB_OK:
                        self.party_note = squadbridge.error_text(value)
                elif kind == "error":
                    self.party_busy = False
                    self.party_note = f"bridge error — {value}"
        except queue.Empty:
            pass
        cap = self.party_capture
        if cap is not None and not cap.running and cap.error and not self.party_note:
            self.party_note = f"capture stopped — {cap.error}"
        if self.party_busy or self.party_bridge is None:
            if not self.party_busy:
                self.party_status.set(self.party_note or "Native bridge not loaded")
        else:
            try:
                self.party_last_status = self.party_bridge.status()
            except Exception:
                self.party_last_status = None
            if self.party_note:
                self.party_status.set(self.party_note)
            else:
                self.party_status.set(squadbridge.format_status(self.party_last_status))
        self.party_audio_status.set(self._audio_state_text())
        self._refresh_party_buttons()
        if not self.exiting:
            self.party_timer = self.root.after(300, self._poll_party)

    def _refresh_party_buttons(self):
        if self.party_bridge is None:
            return
        busy = self.party_busy
        status = self.party_last_status or {}
        signed_in = bool(status.get("signed_in"))
        party = status.get("party") or {}
        live = party.get("stage") == "live"
        mic_on = live and not party.get("microphone_muted", True)
        self.party_signout.configure(
            state="normal" if signed_in and not busy else "disabled")
        self.party_join.configure(
            state="normal" if signed_in and not party and not busy else "disabled")
        self.party_leave.configure(
            state="normal" if party and not busy else "disabled")
        self.party_mic.configure(
            state="normal" if live and not mic_on and not busy else "disabled")
        self.party_mute.configure(
            state="normal" if live and mic_on and not busy else "disabled")
        self.party_silence.configure(
            state="normal" if mic_on and not busy else "disabled")
        speaker_on = self.party_speaker is not None
        speaker_stopping = speaker_on and self.party_speaker.stopping
        self.party_speaker_button.configure(
            text=("Retry speaker stop" if speaker_stopping else
                  "Party speaker: on" if speaker_on else "Party speaker: off"),
            state="normal" if (live or speaker_on) and not busy else "disabled")

    def party_sign_in(self):
        npsso = self.party_npsso.get().strip()
        self.party_npsso.delete(0, tk.END)  # in memory only; never persisted
        if not npsso:
            self.party_note = ("Paste an NPSSO first (playstation.net → Sign-in "
                               "Security → Generate).")
            return
        self.party_last_status = None
        bridge = self.party_bridge
        self._party_call(lambda: bridge.sign_in_npsso(npsso))

    def party_sign_out(self):
        self.party_last_status = None
        self._stop_party_capture()
        self._stop_party_speaker()
        bridge = self.party_bridge
        self._party_call(bridge.sign_out)

    def party_join_clicked(self):
        party_id = self.party_id.get().strip()
        if not party_id:
            self.party_note = "Enter the party ID from the invite first."
            return
        bridge = self.party_bridge
        bridge_only = self.party_bridge_only.get()
        self._party_call(lambda: bridge.join(party_id, bridge_only=bridge_only))

    def party_leave_clicked(self):
        self._stop_party_capture()
        self._stop_party_speaker()
        self._party_call(self.party_bridge.leave)

    def party_enable_mic(self):
        self._party_call(self.party_bridge.enable_microphone,
                         on_ok=self._start_party_capture)

    def party_mute_clicked(self):
        self._stop_party_capture()  # Silence now; the bridge call follows.
        self._party_call(self.party_bridge.mute)

    def party_send_silence(self):
        bridge = self.party_bridge
        self._party_call(lambda: bridge.send_microphone_frame(squadbridge.silence_frame()))

    # --- Party voice sessions (party_audio.py) --------------------------

    def _start_party_capture(self):
        factory = self.party_capture_factory
        if factory is None:
            raise PartyAudioUnavailable(
                "microphone capture is not available on this platform")
        self._stop_party_capture()
        bridge = self.party_bridge
        pump = CapturePump(factory(), bridge.send_microphone_frame)
        pump.start()
        self.party_capture = pump

    def _stop_party_capture(self):
        pump, self.party_capture = self.party_capture, None
        if pump is None:
            return
        try:
            pump.close()
        except PartyAudioUnavailable as exc:
            self.party_note = f"capture stop failed — {exc}"

    def party_speaker_clicked(self):
        if self.party_speaker is not None:
            self._stop_party_speaker()
            return
        factory = self.party_speaker_factory
        if factory is None:
            self.party_note = "speaker output is not available on this platform"
            return
        sink = SpeakerSink(factory())
        try:
            sink.start()
        except PartyAudioUnavailable as exc:
            sink.close()
            self.party_note = f"party speaker failed — {exc}"
            return
        self.party_speaker = sink

    def _stop_party_speaker(self):
        sink = self.party_speaker
        if sink is None:
            return
        try:
            sink.close()
        except PartyAudioUnavailable as exc:
            # Keep the stopped sink/driver alive so a blocked write cannot
            # race with teardown or a newly opened speaker. push() is gated.
            self.party_note = f"speaker stop failed — {exc}"
        else:
            self.party_speaker = None

    def _audio_state_text(self) -> str:
        cap = self.party_capture
        if cap is None:
            capture = "capture off"
        elif cap.running:
            capture = "capture LIVE — mic feeds the party"
        elif cap.error:
            capture = f"capture stopped ({cap.error})"
        else:
            capture = "capture stopped"
        sink = self.party_speaker
        if sink is None:
            speaker = "speaker off"
        elif sink.stopping:
            speaker = "speaker stop pending — retry or restart"
        else:
            speaker = f"speaker on — {sink.written_frames} frames played"
            if sink.dropped_frames:
                speaker += f", {sink.dropped_frames} dropped"
            if sink.error:
                speaker += f" ({sink.error})"
        return f"{capture} • {speaker}"

    def _close_party(self):
        if self.party_timer is not None:
            self.root.after_cancel(self.party_timer)
            self.party_timer = None
        # Voice sessions stop (and their threads join) before the bridge
        # closes: close() requires that no other call is in flight.
        self._stop_party_capture()
        self._stop_party_speaker()
        bridge, self.party_bridge = self.party_bridge, None
        if bridge is not None and not self.party_busy:
            # A busy bridge call must not be closed underneath; the process
            # is exiting anyway and the native side tears down with it.
            bridge.close()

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
        self._close_party()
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
