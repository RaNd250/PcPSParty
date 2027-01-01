"""Tk desktop demo with optional local microphone level test; no live voice services."""

import queue
import threading
import time
import tkinter as tk
from pathlib import Path
import sys
import webbrowser
from tkinter import ttk, simpledialog, messagebox
from . import APP_NAME, OFFLINE_NOTICE
from . import squadbridge
from .model import Party
from .controller import SDLDualSense, ControllerEdges
from .overlay import DesktopOverlay
from .psn import PsnLogin, PsnLoginError, build_login_url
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
                 party_speaker_factory=None, psn=None) -> None:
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
        # PSN sign-in mirrors chiaki-ng's Remote Play OAuth flow (research
        # only); the session is injectable so offline tests never hit Sony.
        # The exchange runs on a worker thread; results are queued and
        # applied by a Tk timer (the worker never touches Tk itself).
        self.psn = psn if psn is not None else PsnLogin()
        self.psn_events: "queue.Queue[tuple]" = queue.Queue()
        self.psn_timer = None
        self.psn_in_flight = False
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

        account = ttk.LabelFrame(root, text="PlayStation account — research sign-in", padding=8)
        account.grid(row=7, column=0, sticky="ew", padx=12, pady=(0, 8))
        account.columnconfigure(0, weight=1)
        psn_controls = ttk.Frame(account)
        psn_controls.grid(row=0, column=0, sticky="w")
        self.psn_signin_button = ttk.Button(psn_controls, text="PSN sign-in (research)",
                                            command=self.psn_signin)
        self.psn_signin_button.pack(side="left", padx=4)
        self.psn_paste_button = ttk.Button(psn_controls, text="Paste PSN redirect URL",
                                           command=self.paste_psn_redirect, state="disabled")
        self.psn_paste_button.pack(side="left", padx=4)
        self.psn_signout_button = ttk.Button(psn_controls, text="PSN sign out",
                                             command=self.psn_signout, state="disabled")
        self.psn_signout_button.pack(side="left", padx=4)
        self.psn_status = tk.StringVar(
            value="Not signed in. Sign-in mirrors chiaki-ng: Sony's authorize page with "
                  "the public Remote Play client identity; Remote Play scopes only, no "
                  "party access, not Sony-approved.")
        ttk.Label(account, textvariable=self.psn_status, wraplength=820).grid(
            row=1, column=0, sticky="w", padx=4, pady=(5, 0))
        ttk.Label(
            account,
            text="Research build: sign in with PlayStation in your browser, then paste "
                 "the redirect URL (remoteplay.dl.playstation.net/remoteplay/redirect?"
                 "code=...) back here. Tokens stay in memory only — never logged, saved "
                 "or exported — and clear on sign out or exit. Not a Sony-sanctioned "
                 "integration.",
            wraplength=820).grid(row=2, column=0, sticky="w", padx=4, pady=(2, 0))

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
        self.party_qr_signin = ttk.Button(npsso_row, text="Sign in (code)",
                                          command=self.party_qr_sign_in_clicked,
                                          state="disabled")
        self.party_qr_signin.pack(side="left", padx=4)
        self.party_signout = ttk.Button(npsso_row, text="Sign out",
                                        command=self.party_sign_out, state="disabled")
        self.party_signout.pack(side="left", padx=4)
        # QR/code-approval sign-in panel: hidden until an exchange runs. The
        # code and approval URL are secrets shown to the signer only; they
        # are never logged or persisted.
        self.party_qr_frame = ttk.LabelFrame(party_frame, text="Sign-in code approval",
                                             padding=4)
        self.party_qr_display = tk.StringVar(value="")
        tk.Label(self.party_qr_frame, textvariable=self.party_qr_display,
                 font=("TkDefaultFont", 16, "bold"), anchor="w").grid(
            row=0, column=0, columnspan=3, sticky="w", padx=4)
        self.party_qr_hint = tk.StringVar(value="")
        ttk.Label(self.party_qr_frame, textvariable=self.party_qr_hint,
                  wraplength=560).grid(row=1, column=0, columnspan=3,
                                       sticky="w", padx=4)
        self.party_qr_url = tk.StringVar(value="")
        ttk.Label(self.party_qr_frame, textvariable=self.party_qr_url,
                  wraplength=560).grid(row=2, column=0, columnspan=3,
                                       sticky="w", padx=4)
        qr_buttons = ttk.Frame(self.party_qr_frame)
        qr_buttons.grid(row=3, column=0, columnspan=3, sticky="w", pady=(4, 0))
        self.party_qr_open = ttk.Button(qr_buttons, text="Open approval page",
                                        command=self.party_qr_open_clicked,
                                        state="disabled")
        self.party_qr_open.pack(side="left", padx=4)
        self.party_qr_copy = ttk.Button(qr_buttons, text="Copy code",
                                        command=self.party_qr_copy_code,
                                        state="disabled")
        self.party_qr_copy.pack(side="left", padx=4)
        self.party_qr_cancel = ttk.Button(qr_buttons, text="Cancel sign-in",
                                          command=self.party_qr_cancel_clicked,
                                          state="disabled")
        self.party_qr_cancel.pack(side="left", padx=4)
        self.party_qr_active = False
        self.party_qr_state = None
        self.party_qr_frame.grid_remove()
        join_row = ttk.Frame(party_frame)
        join_row.grid(row=2, column=0, sticky="ew", pady=(6, 0))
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
        self.party_create = ttk.Button(join_row, text="Create party",
                                       command=self.party_create_clicked, state="disabled")
        self.party_create.pack(side="left", padx=4)
        mic_row = ttk.Frame(party_frame)
        mic_row.grid(row=3, column=0, sticky="ew", pady=(6, 0))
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
        friends_frame = ttk.LabelFrame(party_frame, text="PSN friends & invites",
                                       padding=4)
        friends_frame.grid(row=4, column=0, sticky="ew", pady=(6, 0))
        friends_frame.columnconfigure(0, weight=1)
        friends_buttons = ttk.Frame(friends_frame)
        friends_buttons.grid(row=0, column=0, sticky="w")
        self.party_refresh_friends = ttk.Button(
            friends_buttons, text="Load friends",
            command=self.party_refresh_friends_clicked, state="disabled")
        self.party_refresh_friends.pack(side="left", padx=4)
        self.party_invite = ttk.Button(
            friends_buttons, text="Invite selected",
            command=self.party_invite_clicked, state="disabled")
        self.party_invite.pack(side="left", padx=4)
        self.party_refresh_invites = ttk.Button(
            friends_buttons, text="Refresh invites",
            command=self.party_refresh_invites_clicked, state="disabled")
        self.party_refresh_invites.pack(side="left", padx=4)
        self.friends_note = tk.StringVar(value="Load the friends list after signing in.")
        ttk.Label(friends_buttons, textvariable=self.friends_note,
                  wraplength=560).pack(side="left", padx=8)
        self.friends_tree = ttk.Treeview(
            friends_frame, columns=("name", "status", "playing"), height=6,
            selectmode="extended")
        self.friends_tree.grid(row=1, column=0, sticky="ew", pady=(4, 0))
        self.friends_tree.heading("name", text="Friend")
        self.friends_tree.heading("status", text="Status")
        self.friends_tree.heading("playing", text="Playing")
        self.friends_tree.column("name", width=180)
        self.friends_tree.column("status", width=80)
        self.friends_tree.column("playing", width=240)
        self.party_friend_ids = {}
        self.party_invite_items = {}  # invites_tree iid -> invitation dict
        invites_buttons = ttk.Frame(friends_frame)
        invites_buttons.grid(row=2, column=0, sticky="w", pady=(6, 0))
        self.party_accept_invite = ttk.Button(
            invites_buttons, text="Accept selected",
            command=self.party_accept_invite_clicked, state="disabled")
        self.party_accept_invite.pack(side="left", padx=4)
        self.invites_note = tk.StringVar(
            value="Load incoming invites after signing in.")
        ttk.Label(invites_buttons, textvariable=self.invites_note,
                  wraplength=560).pack(side="left", padx=8)
        self.invites_tree = ttk.Treeview(
            friends_frame, columns=("kind", "from", "session", "players", "join"),
            height=4, selectmode="browse")
        self.invites_tree.bind("<Double-Button-1>",
                               lambda _e: self.party_accept_invite_clicked())
        self.invites_tree.grid(row=3, column=0, sticky="ew", pady=(4, 0))
        self.invites_tree.heading("kind", text="Type")
        self.invites_tree.heading("from", text="From")
        self.invites_tree.heading("session", text="Session")
        self.invites_tree.heading("players", text="Players")
        self.invites_tree.heading("join", text="Join")
        self.invites_tree.column("kind", width=60)
        self.invites_tree.column("from", width=140)
        self.invites_tree.column("session", width=260)
        self.invites_tree.column("players", width=70)
        self.invites_tree.column("join", width=80)
        self.party_status = tk.StringVar(value="Native bridge not loaded")
        ttk.Label(party_frame, textvariable=self.party_status,
                  wraplength=820).grid(row=5, column=0, sticky="w", padx=4, pady=(6, 0))
        self.party_audio_status = tk.StringVar(value="capture off • speaker off")
        ttk.Label(party_frame, textvariable=self.party_audio_status,
                  wraplength=820).grid(row=6, column=0, sticky="w", padx=4, pady=(2, 0))
        ttk.Label(
            party_frame,
            text="Research build: sign in with a six-digit code approved on your phone "
                 "(no password), or paste an NPSSO from playstation.net (Sign-in Security "
                 "\u2192 Generate). Both are held in memory only, never logged or saved. "
                 "Not a Sony-sanctioned integration. Microphone capture runs only "
                 "after Enable mic and stops on Mute/Leave; party audio plays only "
                 "while the speaker is on. Friends and invites are fetched live from "
                 "PSN and shown in memory only.",
            wraplength=820).grid(row=7, column=0, sticky="w", padx=4, pady=(2, 0))
        self.party_bridge = None
        self.party_busy = False
        self.party_note = ""
        self.party_last_status = None
        # One automatic friends load per sign-in session (see
        # _auto_friends_after_signin); resets when the bridge signs out.
        self._auto_friends_started = False
        self.party_events: "queue.Queue[tuple]" = queue.Queue()
        self.party_timer = None
        # The party section is identical frozen and unfrozen: a packaged
        # client discovers only the research bridge bundle shipped in its
        # own bridge/ folder (squadbridge.find_library), source runs search
        # the usual build locations. Either way a missing bridge degrades
        # to a status reason, never a crash.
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

    # --- PSN research sign-in (chiaki-ng parity; see pcpsparty/psn.py) ---

    def psn_signin(self, opener=None):
        if not messagebox.askyesno(
                "PSN research sign-in",
                "This opens Sony's live PlayStation sign-in page using the public\n"
                "Remote Play client identity from chiaki-ng. It is not a Sony-approved\n"
                "integration, may violate Sony's terms, and grants Remote Play scopes\n"
                "only — no party access. Tokens stay in memory and are never logged.\n\n"
                "Continue?", parent=self.root):
            return
        url = build_login_url()
        try:
            opened = bool((opener or webbrowser.open)(url, new=2))
        except (OSError, webbrowser.Error):
            opened = False
        if opened:
            self.psn_status.set(
                "Sign in with PlayStation. When the browser ends on "
                "remoteplay.dl.playstation.net/remoteplay/redirect?code=..., copy that "
                "URL from the address bar and click 'Paste PSN redirect URL'.")
        else:
            try:
                self.root.clipboard_clear()
                self.root.clipboard_append(url)
                self.psn_status.set("Browser unavailable — sign-in URL copied to the "
                                    "clipboard. Open it manually, then paste the redirect URL.")
            except tk.TclError:
                self.psn_status.set("Could not open a browser for PSN sign-in.")
                return
        self.psn_paste_button.configure(state="normal")

    def paste_psn_redirect(self):
        value = simpledialog.askstring(
            "PSN redirect URL",
            "Paste the URL the browser ended on:\n"
            "https://remoteplay.dl.playstation.net/remoteplay/redirect?code=...",
            parent=self.root)
        if value is None:
            return
        self.psn_signin_button.configure(state="disabled")
        self.psn_paste_button.configure(state="disabled")
        self.psn_status.set("Exchanging the authorization code with PlayStation…")
        self.psn_in_flight = True
        threading.Thread(target=self._psn_worker, args=(value,), daemon=True).start()
        if self.psn_timer is None:
            self.psn_timer = self.root.after(150, self._poll_psn)

    def _psn_worker(self, pasted_url):
        try:
            account_id = self.psn.complete_login(pasted_url)
            self.psn_events.put((True, account_id))
        except PsnLoginError as exc:
            self.psn_events.put((False, str(exc)))
        except OSError:
            self.psn_events.put((False, "network error during PSN sign-in."))

    def _poll_psn(self):
        self.psn_timer = None
        while True:
            try:
                ok, detail = self.psn_events.get_nowait()
            except queue.Empty:
                break
            self._psn_done(ok, detail)
        if self.psn_in_flight:
            self.psn_timer = self.root.after(150, self._poll_psn)

    def _psn_done(self, ok, detail):
        self.psn_in_flight = False
        self.psn_signin_button.configure(state="normal")
        if ok:
            expiry = time.strftime("%H:%M:%S", time.localtime(self.psn.expires_at))
            self.psn_status.set(
                f"Research sign-in complete — account {detail}; access token expires "
                f"{expiry} (Remote Play scopes only; no party access).")
            self.psn_signout_button.configure(state="normal")
        else:
            self.psn_status.set("PSN sign-in failed: " + detail)
            if self.psn.signed_in:
                self.psn_signout_button.configure(state="normal")
            else:
                self.psn_paste_button.configure(state="normal")

    def psn_signout(self):
        self.psn.sign_out()
        self.psn_signout_button.configure(state="disabled")
        self.psn_paste_button.configure(state="disabled")
        self.psn_signin_button.configure(state="normal")
        self.psn_status.set("Signed out of the PSN research session; token material "
                            "cleared from memory.")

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
        self.party_status.set("Native bridge loaded. Sign in with a code or an "
                              "NPSSO to start.")

    def _party_playback(self, data: bytes) -> None:
        """Native playback thread -> speaker sink; never touches the bridge."""
        sink = self.party_speaker
        if sink is not None:
            sink.push(data)

    def _party_call(self, action, on_ok=None, event="friends"):
        if self.party_busy or self.party_bridge is None or self.exiting:
            return
        self.party_busy = True
        self.party_note = ""

        def worker():
            code = squadbridge.SB_ERR_INTERNAL
            try:
                result = action()
                if isinstance(result, tuple):
                    result, code = result
                else:
                    code = squadbridge.SB_OK if result is None else result
            except Exception as exc:  # a bridge fault must not kill the app
                self.party_events.put(("error", f"{type(exc).__name__}: {exc}"))
                self.party_events.put(("code", code))
                return
            if code == squadbridge.SB_OK and isinstance(result, list):
                self.party_events.put((event, result))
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
                elif kind == "friends":
                    self._render_friends(value)
                elif kind == "invitations":
                    self._render_invitations(value)
                elif kind == "code":
                    self.party_busy = False
                    if value != squadbridge.SB_OK:
                        self.party_note = squadbridge.error_text(value)
                elif kind == "error":
                    self.party_busy = False
                    self.party_note = f"bridge error — {value}"
        except queue.Empty:
            pass
        self._poll_qr_state()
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
            self._auto_friends_after_signin()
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
        # NPSSO sign-in is only offered while signed out; the code-approval
        # sign-in may start any time (it replaces the session on success),
        # but never while another call holds the bridge or one is running.
        self.party_signin.configure(
            state="normal" if not signed_in and not busy else "disabled")
        self.party_qr_signin.configure(
            state="normal" if not busy and not self.party_qr_active else "disabled")
        self.party_signout.configure(
            state="normal" if signed_in and not busy else "disabled")
        self.party_join.configure(
            state="normal" if signed_in and not party and not busy else "disabled")
        self.party_leave.configure(
            state="normal" if party and not busy else "disabled")
        self.party_create.configure(
            state="normal" if signed_in and not party and not busy else "disabled")
        self.party_refresh_friends.configure(
            state="normal" if signed_in and not busy else "disabled")
        self.party_refresh_invites.configure(
            state="normal" if signed_in and not busy else "disabled")
        self.party_accept_invite.configure(
            state="normal" if signed_in and not busy else "disabled")
        self.party_invite.configure(
            state="normal" if live and not busy and self.party_friend_ids
            else "disabled")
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

    # --- QR / code-approval sign-in -------------------------------------
    # The native bridge runs the blocking exchange on its own worker thread;
    # the GUI polls sb_qr_state_json (bridge memory only, no PSN round trip)
    # and renders the six-digit code and approval URL for the signer. The
    # code and URL are secrets shown to the signer only — never logged.

    def party_qr_sign_in_clicked(self):
        bridge = self.party_bridge
        if bridge is None or self.party_busy or self.party_qr_active:
            return
        code = bridge.qr_sign_in_start()
        if code == squadbridge.SB_OK:
            self.party_note = ""
        elif code == squadbridge.SB_ERR_BUSY:
            self.party_note = "A QR sign-in is already running."
        else:
            self.party_note = squadbridge.error_text(code)

    def party_qr_cancel_clicked(self):
        bridge = self.party_bridge
        if bridge is None:
            return
        bridge.qr_sign_in_cancel()
        self.party_note = "Cancelling the QR sign-in…"

    def party_qr_open_clicked(self):
        url = self.party_qr_url.get().strip()
        if not url:
            return
        try:
            opened = bool(webbrowser.open(url, new=2))
        except (OSError, webbrowser.Error):
            opened = False
        if opened:
            return
        try:
            self.root.clipboard_clear()
            self.root.clipboard_append(url)
            self.party_note = ("Browser unavailable — approval URL copied to the "
                               "clipboard. Open it on your phone.")
        except tk.TclError:
            self.party_note = "Could not open a browser for the approval URL."

    def party_qr_copy_code(self):
        code = str((self.party_qr_state or {}).get("user_code") or "")
        if not code:
            return
        try:
            self.root.clipboard_clear()
            self.root.clipboard_append(code)
            self.party_note = "Code copied to the clipboard."
        except tk.TclError:
            self.party_note = "Could not copy the code."

    def _poll_qr_state(self):
        """Refresh the QR sign-in panel from the native state snapshot.

        Runs on the Tk thread while the bridge is not busy: qr_state_json
        only reads bridge memory, so it is cheap for the 300 ms timer. The
        panel appears while an exchange runs and shows the terminal step once
        it ends; the code and URL are never logged.
        """
        bridge = self.party_bridge
        if bridge is None or self.party_busy or self.exiting:
            return
        try:
            state, code = bridge.qr_state()
        except Exception:
            return
        if code != squadbridge.SB_OK or not isinstance(state, dict):
            return
        if not state.get("active"):
            if self.party_qr_active:  # the exchange just ended
                self.party_qr_active = False
                step = state.get("step")
                if step == "signed_in":
                    self.party_note = "QR sign-in complete — welcome."
                else:
                    self.party_note = ("QR sign-in failed — "
                                       + squadbridge.qr_failure_text(
                                           state.get("failure")))
                self.party_qr_frame.grid_remove()
                self.party_qr_display.set("")
                self.party_qr_hint.set("")
                self.party_qr_url.set("")
                self.party_qr_state = None
                self.party_qr_open.configure(state="disabled")
                self.party_qr_copy.configure(state="disabled")
                self.party_qr_cancel.configure(state="disabled")
            return
        # An exchange is running: show its panel and current step.
        self.party_qr_active = True
        self.party_qr_state = state
        self.party_qr_frame.grid(row=1, column=0, sticky="ew", pady=(6, 0))
        step = state.get("step")
        hint = ""
        if step == "awaiting_approval":
            user_code = str(state.get("user_code") or "")
            self.party_qr_display.set(user_code or "Waiting for approval…")
            self.party_qr_url.set(str(state.get("approval_url") or ""))
            expires = state.get("expires_at") or 0
            if expires:
                stamp = time.strftime("%H:%M:%S", time.localtime(expires / 1000))
                hint = (f"Approve on your phone before {stamp}; this window "
                        "signs you in as soon as you do.")
        elif step == "preparing":
            self.party_qr_display.set("Preparing the sign-in code…")
        elif step == "signing_in":
            self.party_qr_display.set("Code approved — signing in…")
        else:
            self.party_qr_display.set("Signing in…")
        self.party_qr_hint.set(hint)
        awaiting = step == "awaiting_approval"
        self.party_qr_open.configure(state="normal" if awaiting else "disabled")
        self.party_qr_copy.configure(state="normal" if awaiting else "disabled")
        self.party_qr_cancel.configure(state="normal")

    def party_sign_in(self):
        npsso = self.party_npsso.get().strip()
        self.party_npsso.delete(0, tk.END)  # in memory only; never persisted
        if not npsso:
            self.party_note = ("Paste an NPSSO first (playstation.net → Sign-in "
                               "Security → Generate), or use 'Sign in (code)' "
                               "and approve the code on your phone.")
            return
        self.party_last_status = None
        bridge = self.party_bridge
        self._party_call(lambda: bridge.sign_in_npsso(npsso))

    def party_sign_out(self):
        self.party_last_status = None
        self.friends_tree.delete(*self.friends_tree.get_children())
        self.party_friend_ids.clear()
        self.friends_note.set("Load the friends list after signing in.")
        self.invites_tree.delete(*self.invites_tree.get_children())
        self.party_invite_items.clear()
        self.invites_note.set("Load incoming invites after signing in.")
        # Signing out also cancels a running QR exchange on the native side;
        # drop the panel now so its terminal snapshot raises no stale note.
        self.party_qr_active = False
        self.party_qr_state = None
        self.party_qr_frame.grid_remove()
        self.party_qr_display.set("")
        self.party_qr_hint.set("")
        self.party_qr_url.set("")
        self.party_qr_open.configure(state="disabled")
        self.party_qr_copy.configure(state="disabled")
        self.party_qr_cancel.configure(state="disabled")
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

    def _auto_friends_after_signin(self):
        """Load the friends list automatically once per sign-in session.

        Both sign-in paths (NPSSO and code approval) end with the bridge
        reporting signed_in, and _poll_party re-reads that status here while
        idle, so this single transition check covers both completions without
        hooking each one. One attempt per session; if it fails, the manual
        "Load friends" button stays available (no hot retry loop).
        """
        signed_in = bool((self.party_last_status or {}).get("signed_in"))
        if not signed_in:
            self._auto_friends_started = False
            return
        if (self._auto_friends_started or self.party_busy
                or self.party_bridge is None or self.exiting):
            return
        self._auto_friends_started = True
        self.party_refresh_friends_clicked()

    def party_refresh_friends_clicked(self):
        bridge = self.party_bridge
        self.friends_note.set("Loading PSN friends…")
        self._party_call(bridge.friends_json)

    def _render_friends(self, friends):
        self.friends_tree.delete(*self.friends_tree.get_children())
        self.party_friend_ids.clear()
        for friend in friends:
            if not isinstance(friend, dict):
                continue
            account_id = str(friend.get("account_id", ""))
            if not account_id:
                continue
            status = "online" if friend.get("online") else "offline"
            iid = self.friends_tree.insert(
                "", tk.END,
                values=(friend.get("online_id") or "?", status,
                        friend.get("playing") or ""))
            self.party_friend_ids[iid] = account_id
        self.friends_note.set(f"{len(self.party_friend_ids)} friends loaded.")

    def party_refresh_invites_clicked(self):
        bridge = self.party_bridge
        self.invites_note.set("Loading PSN invitations…")
        self._party_call(bridge.invitations_json, event="invitations")

    def _render_invitations(self, invitations):
        self.invites_tree.delete(*self.invites_tree.get_children())
        self.party_invite_items.clear()
        join_text = {
            "joinable": "yes",
            "already_joined": "already in",
            "full": "full",
            "cannot_join": "no",
        }
        for invitation in invitations:
            if not isinstance(invitation, dict):
                continue
            kind = "party" if invitation.get("kind") == "party" else "game"
            inviter = invitation.get("inviter") or "?"
            session = (invitation.get("session_name")
                       or invitation.get("session_id") or "?")
            players = invitation.get("players") or 0
            maximum = invitation.get("max_players") or 0
            players_text = f"{players}/{maximum}" if maximum else str(players)
            joining = join_text.get(str(invitation.get("joining")), "?")
            iid = self.invites_tree.insert(
                "", tk.END, values=(kind, inviter, session, players_text, joining))
            self.party_invite_items[iid] = invitation
        count = len(self.invites_tree.get_children())
        self.invites_note.set(f"{count} invitation(s) loaded.")

    def party_accept_invite_clicked(self):
        selected = self.invites_tree.selection()
        if not selected:
            self.invites_note.set("Select an invitation to accept first.")
            return
        invitation = self.party_invite_items.get(selected[0])
        if not isinstance(invitation, dict):
            return
        if invitation.get("joining") != "joinable":
            self.invites_note.set("This invitation cannot be joined right now.")
            return
        kind = "party" if invitation.get("kind") == "party" else "game"
        session_id = str(invitation.get("session_id") or "")
        if not session_id:
            self.invites_note.set("This invitation carries no session id.")
            return
        bridge = self.party_bridge
        if kind == "party":
            self.invites_note.set("Joining the party…")
            self._stop_party_capture()
            self._stop_party_speaker()
        else:
            self.invites_note.set("Accepting — asking the PS5 cloud console to "
                                  "join; this can take up to a minute…")
        self._party_call(lambda: bridge.accept_invitation(kind, session_id))

    def party_create_clicked(self):
        bridge = self.party_bridge
        bridge_only = self.party_bridge_only.get()
        self.friends_note.set("Starting a new party…")
        self._party_call(lambda: bridge.start_party(bridge_only=bridge_only))

    def party_invite_clicked(self):
        selected = self.friends_tree.selection()
        ids = [self.party_friend_ids[iid] for iid in selected
               if iid in self.party_friend_ids]
        if not ids:
            self.friends_note.set("Select at least one friend to invite.")
            return
        bridge = self.party_bridge
        self.friends_note.set(f"Inviting {len(ids)} friend(s)…")
        self._party_call(lambda: bridge.invite_friends(",".join(ids)))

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
        self.psn.sign_out()
        if self.psn_timer is not None:
            self.root.after_cancel(self.psn_timer)
            self.psn_timer = None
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
