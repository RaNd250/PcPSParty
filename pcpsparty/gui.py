"""Tk desktop client: PSN code sign-in, friends, party and voice via the
native research bridge. Research build; not a Sony-sanctioned integration."""

import queue
import threading
import time
import tkinter as tk
import urllib.request
from pathlib import Path
import sys
import webbrowser
from tkinter import ttk
from . import APP_NAME, OFFLINE_NOTICE
from . import presentation, squadbridge, ui_widgets as uw
from .overlay import DesktopOverlay, decode_avatar, member_label
from .speaker_test import play_test_tone
from .tray import WindowsTray
from .mic_dialog import MicDiagnosticWindow
from .mic_meter import WindowsMicMeter
from .party_audio import (
    CapturePump, PartyAudioUnavailable, SpeakerSink,
    WindowsMicCaptureBackend, WindowsSpeakerBackend,
    enumerate_mic_devices, enumerate_speaker_devices,
)

FRIENDS_REFRESH_SECONDS = 30
INVITES_REFRESH_SECONDS = 10
AVATAR_FETCH_TIMEOUT = 10
AVATAR_MAX_BYTES = 512 * 1024


class PartyWindow:
    def __init__(self, root: tk.Tk, *, mic_factory=None,
                 speaker_player=None, party_capture_factory=None,
                 party_speaker_factory=None) -> None:
        self.root = root
        root.title(f"{APP_NAME} | Research build")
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
        root.geometry("1120x720")
        root.minsize(630, 420)
        root.columnconfigure(0, weight=1)
        root.rowconfigure(1, weight=1)
        self.error = tk.StringVar()
        self.overlay = DesktopOverlay(root, self._overlay_provider)
        self.tray = None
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
        # Local speaker mute (party_audio.SpeakerSink.muted emits silence);
        # the party mic mute is the bridge's own Mute button.
        self.party_speaker_muted = False
        # Device choices: "System default" plus every MME device winmm
        # lists. A change applies the next time capture or the party
        # speaker starts; the backends open their device in start().
        self.mic_device_var = tk.StringVar(value="System default")
        self.speaker_device_var = tk.StringVar(value="System default")
        self._mic_device_ids: dict[str, int] = {}
        self._speaker_device_ids: dict[str, int] = {}
        # Overlay avatars: the friends list supplies account_id -> avatar
        # URL; a worker fetches each URL once, in memory only, for the party
        # members the overlay shows. Fetch failures keep the initials chip.
        self._avatar_urls: dict[str, str] = {}
        self._avatar_bytes: dict[str, bytes] = {}
        self._avatar_failed: set[str] = set()
        self._avatar_inflight: set[str] = set()
        # Periodic refresh deadlines (time.monotonic), armed on sign-in.
        self._friends_due = 0.0
        self._invites_due = 0.0

        self._apply_theme()
        self.banner = tk.Label(root, text=OFFLINE_NOTICE, anchor="w", padx=12,
                               pady=8, bg=uw.HEADER_BG, fg="white", wraplength=590)
        self.banner.grid(row=0, column=0, columnspan=2, sticky="ew")
        self.tabs = ttk.Notebook(root)
        self.tabs.grid(row=1, column=0, sticky="nsew", padx=8, pady=8)
        self.tabs.enable_traversal()
        self.pages = []
        for index, title in enumerate(("Party", "Conversation", "Voice & Devices", "Friends")):
            page = uw.ScrollFrame(self.tabs)
            self.pages.append(page)
            self.tabs.add(page, text=title, underline=0)
            page.body.columnconfigure(0, weight=1)
            root.bind(f"<Control-Key-{index + 1}>",
                      lambda event, i=index: self._select_page(i))
        party, conversation, voice, friends = (page.body for page in self.pages)
        self.side = uw.ScrollFrame(root)
        self.side.body.columnconfigure(0, weight=1)
        self.inline = ttk.Frame(party)
        self.inline.columnconfigure(0, weight=1)
        self.layout = None
        self._roster_key = None
        self.member_count = 0
        root.bind("<Configure>", self._resize, add="+")
        root.bind("<FocusIn>", self._reveal_focus, add="+")
        self._unavailable(conversation, "Party text chat",
                          "The bridge cannot send or receive text messages.", ("Send",))
        self._unavailable(conversation, "Direct messages",
                          "Private messages and one-to-one calls are unavailable.",
                          ("Message", "Call"))
        party_frame = ttk.LabelFrame(party, text="Party • Windows research bridge", padding=8)
        party_frame.grid(row=0, column=0, sticky="ew", padx=6, pady=6)
        party_frame.columnconfigure(0, weight=1)
        signin_row = ttk.Frame(party_frame)
        signin_row.grid(row=0, column=0, sticky="ew")
        self.party_qr_signin = ttk.Button(signin_row, text="Sign in (code)",
                                          command=self.party_qr_sign_in_clicked,
                                          state="disabled")
        self.party_qr_signin.pack(side="left", padx=4)
        self.party_signout = ttk.Button(signin_row, text="Sign out",
                                        command=self.party_sign_out, state="disabled")
        self.party_signout.pack(side="left", padx=4)
        ttk.Label(signin_row, text="A six-digit code is approved on your phone "
                  "or the PlayStation App — no password involved.",
                  wraplength=225).pack(side="left", padx=8)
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
                  wraplength=480).grid(row=1, column=0, columnspan=3,
                                       sticky="w", padx=4)
        self.party_qr_url = tk.StringVar(value="")
        ttk.Label(self.party_qr_frame, textvariable=self.party_qr_url,
                  wraplength=480).grid(row=2, column=0, columnspan=3,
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
        actions = ttk.Frame(party_frame)
        actions.grid(row=3, column=0, sticky="w", pady=6)
        self.party_join = ttk.Button(actions, text="Join party",
                                     command=self.party_join_clicked, state="disabled")
        self.party_join.pack(side="left", padx=4)
        self.party_leave = ttk.Button(actions, text="Leave",
                                      command=self.party_leave_clicked, state="disabled")
        self.party_leave.pack(side="left", padx=4)
        self.party_create = ttk.Button(actions, text="Create party",
                                       command=self.party_create_clicked, state="disabled")
        self.party_create.pack(side="left", padx=4)
        audio = ttk.LabelFrame(voice, text="Party audio • join a live party to enable", padding=8)
        audio.grid(row=0, column=0, sticky="ew", padx=6, pady=6)
        mic_row = ttk.Frame(audio)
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
        speaker_row = ttk.Frame(audio)
        speaker_row.grid(row=4, column=0, sticky="w", pady=6)
        self.party_speaker_button = ttk.Button(
            speaker_row, text="Party speaker: off",
            command=self.party_speaker_clicked, state="disabled")
        self.party_speaker_button.pack(side="left", padx=4)
        self.party_speaker_mute = ttk.Button(
            speaker_row, text="Speaker mute: off",
            command=self.party_speaker_mute_clicked, state="disabled")
        self.party_speaker_mute.pack(side="left", padx=4)
        friends_frame = ttk.LabelFrame(friends, text="PSN friends & invites",
                                       padding=4)
        friends_frame.grid(row=0, column=0, sticky="ew", pady=(6, 0))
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
        self.friends_note = tk.StringVar(
            value="Friends load automatically after signing in "
                  f"(every {FRIENDS_REFRESH_SECONDS} s).")
        ttk.Label(friends_frame, textvariable=self.friends_note, wraplength=480).grid(
            row=4, column=0, sticky="w")
        self.friends_tree = ttk.Treeview(
            friends_frame, columns=("name", "status", "playing"), height=6,
            selectmode="extended")
        self.friends_tree.configure(show="headings")
        self.friends_tree.grid(row=1, column=0, sticky="ew", pady=(4, 0))
        self.friends_tree.heading("name", text="Friend")
        self.friends_tree.heading("status", text="Status")
        self.friends_tree.heading("playing", text="Playing")
        self.friends_tree.column("name", width=180)
        self.friends_tree.column("status", width=80)
        self.friends_tree.column("playing", width=210)
        self.party_friend_ids = {}
        self.party_invite_items = {}  # invites_tree iid -> invitation dict
        invites_buttons = ttk.Frame(friends_frame)
        invites_buttons.grid(row=2, column=0, sticky="w", pady=(6, 0))
        self.party_accept_invite = ttk.Button(
            invites_buttons, text="Accept selected",
            command=self.party_accept_invite_clicked, state="disabled")
        self.party_accept_invite.pack(side="left", padx=4)
        self.invites_note = tk.StringVar(
            value="Invites refresh automatically after signing in "
                  f"(every {INVITES_REFRESH_SECONDS} s).")
        ttk.Label(friends_frame, textvariable=self.invites_note, wraplength=480).grid(
            row=5, column=0, sticky="w")
        self.invites_tree = ttk.Treeview(
            friends_frame, columns=("kind", "from", "session", "players", "join"),
            height=4, selectmode="browse")
        self.invites_tree.bind("<Double-Button-1>",
                               lambda _e: self.party_accept_invite.invoke())
        self.invites_tree.configure(show="headings")
        self.invites_tree.grid(row=3, column=0, sticky="ew", pady=(4, 0))
        self.invites_tree.heading("kind", text="Type")
        self.invites_tree.heading("from", text="From")
        self.invites_tree.heading("session", text="Session")
        self.invites_tree.heading("players", text="Players")
        self.invites_tree.heading("join", text="Join")
        self.invites_tree.column("kind", width=60)
        self.invites_tree.column("from", width=110)
        self.invites_tree.column("session", width=160)
        self.invites_tree.column("players", width=70)
        self.invites_tree.column("join", width=80)
        for tree, row in ((self.friends_tree, 1), (self.invites_tree, 3)):
            bar = ttk.Scrollbar(friends_frame, command=tree.yview)
            bar.grid(row=row, column=1, sticky="ns")
            tree.configure(yscrollcommand=bar.set)
        ttk.Label(friends_frame, wraplength=490, text=(
            "Sign in to load friends and accept invitations. Invite selected requires "
            "a live party. Bridge actions pause during requests.")).grid(row=6, sticky="w")
        self._unavailable(friends, "Friend management",
                          "The bridge cannot block, report or remove friends.",
                          ("Block", "Report", "Remove friend"))
        self.party_status = tk.StringVar(value="Native bridge not loaded")
        for page in (voice, friends):
            ttk.Label(page, textvariable=self.party_status, wraplength=480).grid(
                row=8, column=0, sticky="w", padx=8, pady=4)
        ttk.Label(party_frame, textvariable=self.party_status,
                  wraplength=490).grid(row=5, column=0, sticky="w", padx=4, pady=(6, 0))
        self.party_audio_status = tk.StringVar(value="capture off • speaker off")
        ttk.Label(audio, textvariable=self.party_audio_status,
                  wraplength=490).grid(row=6, column=0, sticky="w", padx=4, pady=(2, 0))
        ttk.Label(
            party_frame,
            text="Research build: sign in with a six-digit code approved on your "
                 "phone or the PlayStation App (no password). The code and "
                 "approval URL are shown to the signer only, never logged. "
                 "Friends and invites refresh automatically and stay in memory "
                 "only; party avatars are fetched for the roster and overlay. "
                 "Not a Sony-sanctioned integration. Microphone capture runs "
                 "only after Enable mic and stops on Mute/Leave; party audio "
                 "plays only while the speaker is on.",
            wraplength=490).grid(row=7, column=0, sticky="w", padx=4, pady=(2, 0))
        self.party_bridge = None
        self.party_busy = False
        self.party_note = ""
        self.party_last_status = None
        # One arming of the periodic refresh per sign-in session (see
        # _auto_friends_after_signin); resets when the bridge signs out.
        self._auto_friends_started = False
        self.party_events: "queue.Queue[tuple]" = queue.Queue()
        self.party_timer = None

        sound = ttk.LabelFrame(voice, text="Sound — devices & local checks", padding=8)
        sound.grid(row=2, column=0, sticky="ew", padx=12, pady=(0, 8))
        sound.columnconfigure(1, weight=1)
        ttk.Label(sound, text="Microphone:").grid(row=0, column=0, sticky="w", padx=4, pady=2)
        self.mic_device_box = ttk.Combobox(sound, textvariable=self.mic_device_var,
                                           state="readonly", width=36)
        self.mic_device_box.grid(row=0, column=1, sticky="w", padx=4, pady=2)
        ttk.Label(sound, text="Speaker:").grid(row=1, column=0, sticky="w", padx=4, pady=2)
        self.speaker_device_box = ttk.Combobox(sound, textvariable=self.speaker_device_var,
                                               state="readonly", width=36)
        self.speaker_device_box.grid(row=1, column=1, sticky="w", padx=4, pady=2)
        ttk.Label(sound, text="A device change applies the next time capture or "
                  "the party speaker starts. Local checks use system defaults.", wraplength=355).grid(
            row=2, column=1, sticky="w", padx=4)
        checks = ttk.Frame(sound)
        checks.grid(row=3, column=0, columnspan=2, sticky="w", pady=(6, 0))
        ttk.Button(checks, text="Microphone test",
                   command=self.open_local_mic,
                   state="normal" if self.mic_supported else "disabled").pack(side="left", padx=4)
        self.speaker_button = ttk.Button(checks, text="Play test tone", command=self.test_speaker,
                                         state="normal" if sys.platform == "win32" or speaker_player is not None else "disabled")
        self.speaker_button.pack(side="left", padx=4)
        ttk.Label(sound, textvariable=self.error, foreground="#B00020",
                  wraplength=480).grid(row=4, column=0, columnspan=2, sticky="w", padx=4)

        self._unavailable(voice, "Additional voice controls",
                          "The bridge has no deafen control or live mic meter. "
                          "Speaker off stops local playback. The microphone test is local.",
                          ("Deafen", "Live party mic level"))
        self._unavailable(party, "Party management",
                          "Invite friends from Friends. The bridge cannot remove members.",
                          ("Remove member",))
        overlay_controls = ttk.LabelFrame(party, text="Optional desktop overlay (live party)", padding=8)
        overlay_controls.grid(row=3, column=0, sticky="ew", padx=12, pady=(0, 8))
        self.overlay_button = ttk.Button(overlay_controls, text="Show overlay", command=self.toggle_overlay)
        self.overlay_button.grid(row=0, column=0, padx=4)
        self.overlay_corner = tk.StringVar(value="top-right")
        corners = ttk.Combobox(overlay_controls, textvariable=self.overlay_corner,
                               values=("top-right", "top-left", "bottom-right", "bottom-left"),
                               state="readonly", width=14)
        corners.grid(row=0, column=1, padx=4)
        corners.bind("<<ComboboxSelected>>", lambda _e: self.overlay.set_corner(self.overlay_corner.get()))
        self.overlay_status = tk.StringVar(value="Hidden • borderless/windowed games only")
        ttk.Label(overlay_controls, textvariable=self.overlay_status, wraplength=440).grid(row=1, columnspan=2, column=0, sticky="w")

        self.summary = tk.StringVar(value="Capture off • speaker off")
        tk.Label(root, textvariable=self.summary, bg=uw.NAV_BG, fg=uw.NAV_FG,
                 anchor="w", padx=12, pady=6, wraplength=590).grid(
                     row=2, column=0, columnspan=2, sticky="ew")
        # The party section is identical frozen and unfrozen: a packaged
        # client discovers only the research bridge bundle shipped in its
        # own bridge/ folder (squadbridge.find_library), source runs search
        # the usual build locations. Either way a missing bridge degrades
        # to a status reason, never a crash.
        self._populate_device_choices()
        if self.party_capture_factory is None:
            self.mic_device_box.configure(state="disabled")
        if self.party_speaker_factory is None:
            self.speaker_device_box.configure(state="disabled")
        if sys.platform != "win32":
            ttk.Label(sound, text="Hardware audio and device selection require Windows.").grid(
                row=5, columnspan=2, sticky="w")
        self._load_party_bridge()
        self.party_timer = self.root.after(300, self._poll_party)

        root.bind("<Unmap>", self._main_unmap, add="+")
        root.protocol("WM_DELETE_WINDOW", self.close)
        menu = tk.Menu(root)
        file_menu = tk.Menu(menu, tearoff=False)
        file_menu.add_command(label="Exit", command=self.exit_app)
        menu.add_cascade(label="File", menu=file_menu)
        root.config(menu=menu)

    def _apply_theme(self) -> None:
        style = ttk.Style(self.root)
        try:
            style.theme_use("clam")  # honours colours on every platform
        except tk.TclError:
            return
        bg = uw.CONTENT_BG
        self.root.configure(bg=bg)
        for name in ("TFrame", "TLabel", "TLabelframe", "TCheckbutton", "TRadiobutton"):
            style.configure(name, background=bg, foreground=uw.TEXT)
        style.configure("TLabelframe.Label", background=bg, foreground=uw.TEXT,
                        font=("TkDefaultFont", 9, "bold"))
        style.configure("TButton", padding=(10, 4))
        style.configure("TNotebook", background=bg)
        style.configure("TNotebook.Tab", padding=(8, 6), background="#dfe5ee",
                        foreground=uw.TEXT)
        style.map("TNotebook.Tab",
                  background=[("selected", "#ffffff")],
                  foreground=[("selected", uw.ACCENT)])
        style.map("TButton", foreground=[("disabled", "#5f6b78")],
                  bordercolor=[("focus", uw.FOCUS)])
        # Keyboard focus must be visible on every focusable ttk control.
        for name in ("TButton", "TCheckbutton", "TRadiobutton"):
            style.configure(name, focuscolor=uw.FOCUS)
        style.map("TEntry", bordercolor=[("focus", uw.FOCUS)])
        style.map("TCombobox", bordercolor=[("focus", uw.FOCUS)])

    def _select_page(self, index):
        self.tabs.select(index)
        self.tabs.focus_set()
        return "break"

    def _reveal_focus(self, event):
        for page in self.pages:
            if str(event.widget).startswith(str(page.body) + "."):
                page.reveal(event.widget)
                break

    @staticmethod
    def _unavailable(parent, title, reason, actions):
        frame = ttk.LabelFrame(parent, text=title, padding=8)
        frame.grid(row=parent.grid_size()[1], column=0, sticky="ew", padx=6, pady=6)
        tk.Label(frame, text=reason, bg=uw.NOTICE_BG, fg=uw.TEXT, justify="left",
                 wraplength=470, padx=6, pady=6).pack(anchor="w", pady=4)
        for label in actions:
            ttk.Button(frame, text=label, state="disabled").pack(side="left", padx=4)

    def _resize(self, event):
        if event.widget is not self.root:
            return
        spec = presentation.layout_for_width(event.width)
        self.banner.configure(wraplength=event.width - 32)
        if spec == self.layout:
            return
        self.layout = spec
        if spec.show_side:
            self.inline.grid_remove()
            self.side.canvas.configure(width=spec.side_width - 24)
            self.side.grid(row=1, column=1, sticky="ns", pady=8)
        else:
            self.side.grid_remove()
            self.inline.grid(row=4, column=0, sticky="ew", padx=6)
        self._render_members()

    def _render_members(self):
        if self.layout is None:
            return
        status, members = self._overlay_provider()
        if not (status or {}).get("signed_in"):
            members = []
        spec = self.layout
        key = (spec, members)
        if key == self._roster_key:
            return
        self._roster_key = key
        self.member_count = len(members)
        for parent in (self.side.body, self.inline):
            for child in parent.winfo_children():
                child.destroy()
        parent = self.side.body if spec.show_side else self.inline
        ttk.Label(parent, text=f"Participants ({len(members)})",
                  font=("TkDefaultFont", 11, "bold")).grid(sticky="w", pady=8)
        if not members:
            ttk.Label(parent, text="No members reported").grid(sticky="w")
        for member in members:
            name, marker = member_label(member)
            row = tk.Frame(parent, bg=uw.SIDE_BG)
            row.grid(sticky="ew", pady=spec.card_pad)
            size = spec.avatar_size
            avatar = tk.Canvas(row, width=size, height=size, bg=uw.SIDE_BG,
                               highlightthickness=0)
            avatar.pack(side="left", padx=4)
            avatar.photo = decode_avatar(member["avatar_bytes"], avatar)
            if avatar.photo:
                avatar.create_image(size // 2, size // 2, image=avatar.photo)
            else:
                uw.draw_avatar(avatar, presentation.initials(name),
                               presentation.avatar_color(name), size=size)
            tk.Label(row, text=name + (f" • {marker}" if marker else ""),
                     bg=uw.SIDE_BG, fg=uw.TEXT, wraplength=145,
                     justify="left").pack(side="left")

    def _populate_device_choices(self):
        """Fill the device dropdowns; an unusable audio API degrades to
        'System default' only (the backends would fail to open anyway)."""
        for box, var, enumerate_fn, ids in (
                (self.mic_device_box, self.mic_device_var,
                 enumerate_mic_devices, self._mic_device_ids),
                (self.speaker_device_box, self.speaker_device_var,
                 enumerate_speaker_devices, self._speaker_device_ids)):
            try:
                devices = enumerate_fn()
            except PartyAudioUnavailable:
                devices = []
            labels = ["System default"]
            ids.clear()
            for device_id, name in devices:
                # The id suffix keeps labels unique even when two devices
                # report the same product name.
                label = f"{name} (#{device_id})"
                ids[label] = device_id
                labels.append(label)
            box["values"] = labels
            var.set("System default")

    def _selected_mic_device_id(self):
        """device_id for the dropdown choice; None means the system default."""
        return self._mic_device_ids.get(self.mic_device_var.get())

    def _selected_speaker_device_id(self):
        return self._speaker_device_ids.get(self.speaker_device_var.get())

    def _overlay_provider(self):
        """(bridge status snapshot, party members with cached avatar bytes)
        for the overlay; read through by DesktopOverlay.refresh only."""
        status = self.party_last_status
        members = []
        for member in ((status or {}).get("party") or {}).get("members") or []:
            if isinstance(member, dict):
                row = dict(member)
                row["avatar_bytes"] = self._avatar_bytes.get(
                    str(member.get("account_id") or ""))
                members.append(row)
        return status, members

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
        self.party_status.set("Native bridge loaded. Sign in with a code to start.")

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
        self._periodic_refresh()
        self._poll_avatars()
        cap = self.party_capture
        if cap is not None and not cap.running and cap.error and not self.party_note:
            self.party_note = f"capture stopped — {cap.error}"
        if self.party_bridge is not None and not self.party_busy:
            try:
                self.party_last_status = self.party_bridge.status()
            except Exception:
                self.party_last_status = None
            self._auto_friends_after_signin()
            if self.party_note:
                self.party_status.set(self.party_note)
            else:
                self.party_status.set(squadbridge.format_status(self.party_last_status))
        self._render_members()
        audio = self._audio_state_text()
        self.party_audio_status.set(audio)
        noun = "member" if self.member_count == 1 else "members"
        self.summary.set(f"{self.member_count} {noun} • {audio}")
        self._refresh_party_buttons()
        if self.overlay.visible:
            self.overlay.refresh()
        if not self.exiting:
            self.party_timer = self.root.after(300, self._poll_party)

    def _periodic_refresh(self):
        """Friends every 30 s and invites every 10 s while signed in.

        Deadlines are armed on the sign-in transition; a busy bridge delays
        a refresh to the next idle tick without skipping its period (the
        deadline only advances when the refresh actually starts)."""
        if self.party_busy or self.party_bridge is None or self.exiting:
            return
        if not (self.party_last_status or {}).get("signed_in"):
            return
        now = time.monotonic()
        if now >= self._friends_due:
            self._friends_due = now + FRIENDS_REFRESH_SECONDS
            self.party_refresh_friends_clicked()
        now = time.monotonic()
        if now >= self._invites_due and not self.party_busy:
            self._invites_due = now + INVITES_REFRESH_SECONDS
            self.party_refresh_invites_clicked()

    def _refresh_party_buttons(self):
        if self.party_bridge is None:
            return
        busy = self.party_busy
        status = self.party_last_status or {}
        signed_in = bool(status.get("signed_in"))
        party = status.get("party") or {}
        live = party.get("stage") == "live"
        mic_on = live and not party.get("microphone_muted", True)
        # The code-approval sign-in may start any time (it replaces the
        # session on success), but never while another call holds the bridge
        # or one is running.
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
            state="normal" if live and not mic_on and not busy
            and self.party_capture_factory is not None else "disabled")
        self.party_mute.configure(
            state="normal" if live and mic_on and not busy else "disabled")
        self.party_silence.configure(
            state="normal" if mic_on and not busy else "disabled")
        speaker_on = self.party_speaker is not None
        speaker_stopping = speaker_on and self.party_speaker.stopping
        self.party_speaker_button.configure(
            text=("Retry speaker stop" if speaker_stopping else
                  "Party speaker: on" if speaker_on else "Party speaker: off"),
            state="normal" if (speaker_on or (live and self.party_speaker_factory is not None))
            and not busy else "disabled")
        self.party_speaker_mute.configure(
            text=("Speaker mute: on" if self.party_speaker_muted else "Speaker mute: off"),
            state="normal" if signed_in and not busy else "disabled")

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
        # Session data (friend avatar URLs, fetched bytes) clears with sign-out.
        self._render_members()
        self.party_audio_status.set(self._audio_state_text())
        self.summary.set(self.party_audio_status.get())
        self._avatar_urls.clear()
        self._avatar_bytes.clear()
        self._avatar_failed.clear()
        self._avatar_inflight.clear()
        self.party_speaker_muted = False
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
        """Arm the periodic friends/invites refresh on the sign-in transition.

        The code-approval exchange ends with the bridge reporting signed_in,
        and _poll_party re-reads that status here while idle, so this single
        transition check arms both refresh cycles without hooking the
        exchange itself. _periodic_refresh then keeps the lists fresh for as
        long as the session stays signed in; signing out disarms them.
        """
        signed_in = bool((self.party_last_status or {}).get("signed_in"))
        if not signed_in:
            self._auto_friends_started = False
            self._friends_due = 0.0
            self._invites_due = 0.0
            return
        if (self._auto_friends_started or self.party_busy
                or self.party_bridge is None or self.exiting):
            return
        self._auto_friends_started = True
        now = time.monotonic()
        self._friends_due = now
        self._invites_due = now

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
            avatar_url = str(friend.get("avatar_url") or "")
            if avatar_url:
                self._avatar_urls[account_id] = avatar_url
            online = friend.get("online")
            status = "online" if online is True else "offline" if online is False else "unknown"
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
        self.party_status.set("Starting a new party…")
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
        pump = CapturePump(factory(device_id=self._selected_mic_device_id()),
                           bridge.send_microphone_frame)
        self.capture_device = pump.start()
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
        sink = SpeakerSink(factory(device_id=self._selected_speaker_device_id()))
        sink.muted = self.party_speaker_muted
        try:
            sink.start()
        except PartyAudioUnavailable as exc:
            sink.close()
            self.party_note = f"party speaker failed — {exc}"
            return
        self.party_speaker = sink

    def party_speaker_mute_clicked(self):
        """Mute/unmute party speaker output locally (silence, never silence
        plus stop); the party mic mute is the bridge's own Mute button."""
        self.party_speaker_muted = not self.party_speaker_muted
        if self.party_speaker is not None:
            self.party_speaker.muted = self.party_speaker_muted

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
            capture = f"capture running • {self.capture_device or 'input name unavailable'}"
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
            state = "muted (silence)" if sink.muted else "on"
            speaker = f"speaker {state} — {sink.written_frames} frames written"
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

    # --- Party member avatars (roster and overlay) ----------------------------
    # The friends list supplies each account's avatar URL; party members'
    # avatars are fetched once in the background and shown in
    # memory only. URLs come from PSN via the bridge (not user input); only
    # https is accepted, bytes are size-capped, and a failure keeps the
    # initials chip with no retry loop.

    def _poll_avatars(self):
        if not self._avatar_urls:
            return
        status = self.party_last_status or {}
        for member in ((status.get("party") or {}).get("members")) or []:
            if not isinstance(member, dict):
                continue
            account_id = str(member.get("account_id") or "")
            url = self._avatar_urls.get(account_id)
            if not url or account_id in self._avatar_bytes \
                    or account_id in self._avatar_failed \
                    or account_id in self._avatar_inflight:
                continue
            self._avatar_inflight.add(account_id)
            threading.Thread(target=self._fetch_avatar,
                             args=(account_id, url), daemon=True).start()

    def _fetch_avatar(self, account_id: str, url: str) -> None:
        try:
            if not url.startswith("https://"):
                raise ValueError("non-HTTPS avatar URL")
            request = urllib.request.Request(url, headers={"User-Agent": APP_NAME})
            with urllib.request.urlopen(request, timeout=AVATAR_FETCH_TIMEOUT) as response:
                data = response.read(AVATAR_MAX_BYTES)
            self._avatar_bytes[account_id] = data
        except Exception:
            self._avatar_failed.add(account_id)
        finally:
            self._avatar_inflight.discard(account_id)

    def open_local_mic(self):
        if self.mic_diagnostic is not None:
            self.mic_diagnostic.window.deiconify()
            self.mic_diagnostic.window.lift()
            return
        self.mic_diagnostic = MicDiagnosticWindow(
            self.root, factory=self.mic_factory, supported=self.mic_supported,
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
        self._close_party()
        if self.tray is not None:
            self.tray.close()
            self.tray = None
        self.overlay.hide()
        self.root.destroy()