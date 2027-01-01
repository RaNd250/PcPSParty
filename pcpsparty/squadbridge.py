"""ctypes binding for the native squadbridge C ABI (research, P2).

The native library is built separately from native/chiaki-party (see its
README for the toolchain requirements). When it is missing or refuses to
open, :func:`load` returns ``(None, reason)`` and the party UI stays
disabled: the prototype never fakes a bridge.

Security: an NPSSO value is handed to the native bridge once, held in the
native process memory only, and never logged, persisted or echoed by this
module. The bridge keeps no state on disk.

Threading: every method may be called from any thread (the native side
serializes with its own mutex). ``on_status``/``on_playback`` fire on native
threads: GUI code must marshal them (queue + ``after``) and must not call
back into the bridge from them. ``close`` requires that no other call is in
flight.
"""
from __future__ import annotations

import ctypes
import json
import os
import struct
import sys
from pathlib import Path

# Result codes; mirror native/chiaki-party/squadbridge.h (a test checks the
# header against these values).
SB_OK = 0
SB_ERR_NOT_OPEN = -1
SB_ERR_INTERNAL = -2
SB_ERR_INVALID_ARG = -3
SB_ERR_NOT_SIGNED_IN = -4
SB_ERR_SIGN_IN_REJECTED = -5
SB_ERR_SIGN_IN_FAILED = -6
SB_ERR_PARTY_UNAVAILABLE = -7
SB_ERR_INVALID_PARTY = -8
SB_ERR_JOIN_REFUSED = -9
SB_ERR_NOT_IN_PARTY = -10
SB_ERR_ALREADY_IN_PARTY = -11
SB_ERR_MIC_DISABLED = -12
SB_ERR_PSN_FAILED = -13
SB_ERR_BUSY = -14
SB_ERR_CONSOLE_UNAVAILABLE = -15

ERROR_TEXT = {
    SB_OK: "ok",
    SB_ERR_NOT_OPEN: "bridge is not open",
    SB_ERR_INTERNAL: "internal bridge error",
    SB_ERR_INVALID_ARG: "invalid argument",
    SB_ERR_NOT_SIGNED_IN: "sign in first",
    SB_ERR_SIGN_IN_REJECTED: "PSN rejected the sign-in or requires verification",
    SB_ERR_SIGN_IN_FAILED: "sign-in failed (network, rate limit or malformed NPSSO)",
    SB_ERR_PARTY_UNAVAILABLE: "party voice is unavailable in this build",
    SB_ERR_INVALID_PARTY: "invalid party id",
    SB_ERR_JOIN_REFUSED: "join refused",
    SB_ERR_NOT_IN_PARTY: "not in a party",
    SB_ERR_ALREADY_IN_PARTY: "already in a party; leave first",
    SB_ERR_MIC_DISABLED: "microphone not enabled or the visit is not live",
    SB_ERR_PSN_FAILED: "PSN did not answer the request",
    SB_ERR_BUSY: "a QR sign-in is already running",
    SB_ERR_CONSOLE_UNAVAILABLE: "no PS5 console is available for this join",
}

# Human text for the QR sign-in failure kinds emitted by the native bridge
# (the stable "failure" keys of the qr_state snapshot).
QR_FAILURE_TEXT = {
    "invalid_request": "the sign-in request was not usable",
    "cancelled": "the sign-in was cancelled",
    "transport": "the network failed during the sign-in",
    "rejected": "PSN rejected the sign-in",
    "rate_limited": "PSN rate-limited the sign-in",
    "unavailable": "PSN is unavailable",
    "malformed": "PSN's reply could not be read",
    "declined": "the approval was declined on the phone",
    "verification_required": "PSN kept asking for verification until no code was left",
    "expired": "the code expired before it was approved",
    "layout_changed": "Sony's sign-in page changed; the bridge could not read it",
}


def qr_failure_text(kind: str | None) -> str:
    """One-line human text for a QR sign-in failure kind."""
    if not kind:
        return "the sign-in failed"
    return QR_FAILURE_TEXT.get(kind, f"the sign-in failed ({kind})")

SAMPLES_PER_FRAME = 960  # 20 ms at 48 kHz, int16 mono


class BridgeUnavailable(RuntimeError):
    """The native library is missing, unloadable, or refused to open."""


def error_text(code: int) -> str:
    return ERROR_TEXT.get(code, f"unknown error {code}")


def parse_status(text: str | None) -> dict | None:
    """Decode a native status snapshot; None when absent or malformed."""
    if not text:
        return None
    try:
        value = json.loads(text)
    except (TypeError, ValueError):
        return None
    return value if isinstance(value, dict) else None


def format_status(status: dict | None) -> str:
    """One-line human status for the GUI, from a parsed snapshot."""
    if not status:
        return "no bridge"
    if not status.get("signed_in"):
        return "signed out"
    party = status.get("party")
    if not party:
        return "signed in — not in a party"
    line = (f"party {party.get('party_id', '?')}: {party.get('stage', '?')}, "
            f"mic {'muted' if party.get('microphone_muted') else 'open'}")
    problem = party.get("problem")
    if problem:
        line += f" ({problem})"
    members = party.get("members") or []
    if members:
        names = ", ".join(
            f"{m.get('online_id', '?')}{' (you)' if m.get('you') else ''}"
            for m in members if isinstance(m, dict))
        if names:
            line += f" — {len(members)}: {names}"
    return line


def parse_friends(text: str | None) -> list[dict] | None:
    """Decode a native friends snapshot; None when absent or malformed."""
    if not text:
        return None
    try:
        value = json.loads(text)
    except (TypeError, ValueError):
        return None
    return value if isinstance(value, list) else None


def parse_invitations(text: str | None) -> list[dict] | None:
    """Decode a native invitations snapshot; None when absent or malformed."""
    if not text:
        return None
    try:
        value = json.loads(text)
    except (TypeError, ValueError):
        return None
    return value if isinstance(value, list) else None


def parse_qr_state(text: str | None) -> dict | None:
    """Decode a native QR sign-in state snapshot; None when absent or malformed.

    The snapshot's ``user_code`` and ``approval_url`` are secrets meant for
    the person signing in only: display them, never log or persist them.
    """
    if not text:
        return None
    try:
        value = json.loads(text)
    except (TypeError, ValueError):
        return None
    return value if isinstance(value, dict) else None


def silence_frame() -> bytes:
    """One 20 ms frame of silence, for send-path QA without a microphone."""
    return b"\x00" * (SAMPLES_PER_FRAME * 2)


_SHARED_NAMES = (
    "libsquaddock_party_bridge_shared.so",
    "libsquaddock_party_bridge_shared.dylib",
    "squaddock_party_bridge_shared.dll",
)
_GLOBS = ("**/libsquaddock_party_bridge_shared.*", "**/squaddock_party_bridge_shared.*")


def _candidate_paths() -> list[Path]:
    here = Path(__file__).resolve()
    roots = [here.parent.parent, Path.cwd(), here.parent.parent / "native" / "chiaki-party"]
    candidates: list[Path] = []
    override = os.environ.get("SQUADBRIDGE_LIBRARY")
    if override:
        candidates.append(Path(override))
    for root in roots:
        for name in _SHARED_NAMES:
            candidates.append(root / "build" / name)
            candidates.append(root / name)
        if root.is_dir():
            for pattern in _GLOBS:
                candidates.extend(sorted(root.glob(pattern))[:4])
    return [c for c in candidates if isinstance(c, Path)]


def _bundled_bridge_candidates() -> list[Path]:
    """Frozen packages load only the bridge bundle shipped beside the exe.

    The packaging step places the research bridge plus its whole runtime
    closure in a ``bridge`` folder next to ``SquadDock.exe`` (PyInstaller
    also exposes that folder as ``sys._MEIPASS``). Nothing else on the
    machine — no environment override, no argument, no cwd — is ever
    searched when frozen, so a packaged client cannot pick up an external
    or tampered transport library.
    """
    roots = [Path(sys.executable).resolve().parent]
    meipass = getattr(sys, "_MEIPASS", None)
    if meipass:
        roots.append(Path(meipass).resolve())
    candidates: list[Path] = []
    for root in roots:
        folder = root / "bridge"
        if not folder.is_dir():
            continue
        for name in _SHARED_NAMES:
            candidates.append(folder / name)
        for pattern in ("squaddock_party_bridge_shared.*",
                        "libsquaddock_party_bridge_shared.*"):
            candidates.extend(sorted(folder.glob(pattern))[:2])
    return candidates


def find_library(library_path: str | os.PathLike | None = None) -> Path | None:
    """Locate the shared bridge; frozen packages search only the bundled copy."""
    if getattr(sys, "frozen", False):
        for candidate in _bundled_bridge_candidates():
            if candidate.is_file():
                return candidate
        return None
    if library_path is not None:
        path = Path(library_path)
        return path if path.is_file() else None
    for candidate in _candidate_paths():
        if candidate.is_file():
            return candidate
    return None


class SquadBridge:
    """A loaded, opened native bridge. One per process for the prototype."""

    def __init__(self, library_path: str | os.PathLike | None = None, *,
                 on_status=None, on_playback=None) -> None:
        path = find_library(library_path)
        if path is None:
            raise BridgeUnavailable(
                "native squadbridge library not found; build it per "
                "native/chiaki-party/README.md")
        self._dll_dirs: list = []
        self._register_dll_dir(path)
        try:
            self._lib = ctypes.CDLL(str(path))
        except OSError as exc:
            raise BridgeUnavailable(f"could not load {path}: {exc}") from exc
        self.library_path = path
        self._configure()
        # Trampolines must outlive the bridge: keep strong references.
        # ctypes rejects None for a CFUNCTYPE parameter, so an absent
        # callback is passed as a NULL-address instance of the same type.
        self._trampolines: list = []

        def deliver_status(text, _user):
            on_status(text.decode("utf-8", "replace") if text else "")

        def deliver_playback(samples, count, _user):
            on_playback(ctypes.string_at(samples, count * 2)
                        if samples and count else b"")

        status_cb = (self._status_fn_type(deliver_status) if on_status is not None
                     else self._status_fn_type())
        playback_cb = (self._playback_fn_type(deliver_playback)
                       if on_playback is not None else self._playback_fn_type())
        self._trampolines.extend((status_cb, playback_cb))
        err = ctypes.c_char_p()
        handle = self._lib.sb_open(status_cb, playback_cb, None, ctypes.byref(err))
        if not handle:
            message = (err.value.decode("utf-8", "replace") if err.value
                       else "bridge refused to open")
            raise BridgeUnavailable(message)
        self._handle = handle
        self._closed = False

    def _register_dll_dir(self, path: Path) -> None:
        """Make the bridge DLL's own folder resolvable for its dependencies.

        Windows does not search a loaded DLL's folder for that DLL's own
        dependencies by default, so a runtime bundle (bridge DLL + curl,
        OpenSSL, Opus, mingw runtime siblings) would not load unless its
        folder is registered. The returned handles keep the registration
        for the process lifetime; closing one would silently remove the
        search path, so they are never released here.
        """
        if sys.platform != "win32":
            return
        add = getattr(os, "add_dll_directory", None)
        if add is None:  # Python < 3.8: fall back to whatever PATH offers.
            return
        try:
            self._dll_dirs.append(add(str(path.parent)))
        except OSError:
            pass

    @classmethod
    def try_open(cls, library_path=None, **kwargs):
        """Return ``(bridge, None)`` or ``(None, reason)``; never raises."""
        try:
            return cls(library_path, **kwargs), None
        except BridgeUnavailable as exc:
            return None, str(exc)
        except Exception as exc:  # an incompatible or corrupt library must
            return None, f"{type(exc).__name__}: {exc}"  # degrade, not crash

    def _configure(self) -> None:
        lib = self._lib
        void_p = ctypes.c_void_p
        c_int_p = ctypes.POINTER(ctypes.c_int16)
        self._status_fn_type = ctypes.CFUNCTYPE(None, ctypes.c_char_p, void_p)
        self._playback_fn_type = ctypes.CFUNCTYPE(None, c_int_p, ctypes.c_size_t, void_p)
        lib.sb_open.restype = void_p
        lib.sb_open.argtypes = [self._status_fn_type, self._playback_fn_type,
                                void_p, ctypes.POINTER(ctypes.c_char_p)]
        lib.sb_close.argtypes = [void_p]
        lib.sb_sign_out.argtypes = [void_p]
        lib.sb_sign_in_npsso.argtypes = [void_p, ctypes.c_char_p]
        lib.sb_sign_in_npsso.restype = ctypes.c_int
        lib.sb_is_signed_in.argtypes = [void_p]
        lib.sb_is_signed_in.restype = ctypes.c_int
        lib.sb_party_available.argtypes = [void_p]
        lib.sb_party_available.restype = ctypes.c_int
        lib.sb_join.argtypes = [void_p, ctypes.c_char_p, ctypes.c_int]
        lib.sb_join.restype = ctypes.c_int
        lib.sb_leave.argtypes = [void_p]
        lib.sb_leave.restype = ctypes.c_int
        lib.sb_enable_microphone.argtypes = [void_p]
        lib.sb_enable_microphone.restype = ctypes.c_int
        lib.sb_mute.argtypes = [void_p]
        lib.sb_mute.restype = ctypes.c_int
        lib.sb_send_microphone.argtypes = [void_p, c_int_p, ctypes.c_size_t]
        lib.sb_send_microphone.restype = ctypes.c_int
        lib.sb_status_json.restype = void_p
        lib.sb_status_json.argtypes = [void_p]
        lib.sb_friends_json.restype = ctypes.c_int
        lib.sb_friends_json.argtypes = [void_p, ctypes.POINTER(void_p),
                                        ctypes.POINTER(ctypes.c_char_p)]
        lib.sb_invitations_json.restype = ctypes.c_int
        lib.sb_invitations_json.argtypes = [void_p, ctypes.POINTER(void_p),
                                            ctypes.POINTER(ctypes.c_char_p)]
        lib.sb_start_party.argtypes = [void_p, ctypes.c_int]
        lib.sb_start_party.restype = ctypes.c_int
        lib.sb_invite_friends.argtypes = [void_p, ctypes.c_char_p]
        lib.sb_invite_friends.restype = ctypes.c_int
        lib.sb_qr_sign_in_start.argtypes = [void_p, ctypes.c_char_p]
        lib.sb_qr_sign_in_start.restype = ctypes.c_int
        lib.sb_qr_sign_in_cancel.argtypes = [void_p]
        lib.sb_qr_state_json.restype = ctypes.c_int
        lib.sb_qr_state_json.argtypes = [void_p, ctypes.POINTER(void_p),
                                         ctypes.POINTER(ctypes.c_char_p)]
        lib.sb_accept_invitation.argtypes = [void_p, ctypes.c_char_p,
                                             ctypes.c_char_p]
        lib.sb_accept_invitation.restype = ctypes.c_int
        lib.sb_free_string.argtypes = [void_p]

    @property
    def closed(self) -> bool:
        return self._closed

    def sign_in_npsso(self, npsso: str) -> int:
        if self._closed:
            return SB_ERR_NOT_OPEN
        return self._lib.sb_sign_in_npsso(self._handle, npsso.encode("utf-8"))

    def sign_out(self) -> None:
        if not self._closed:
            self._lib.sb_sign_out(self._handle)

    def is_signed_in(self) -> bool:
        return bool(self._lib.sb_is_signed_in(self._handle)) if not self._closed else False

    def party_available(self) -> bool:
        return bool(self._lib.sb_party_available(self._handle)) if not self._closed else False

    def join(self, party_id: str, *, bridge_only: bool = True) -> int:
        if self._closed:
            return SB_ERR_NOT_OPEN
        return self._lib.sb_join(self._handle, party_id.encode("utf-8"),
                                 1 if bridge_only else 0)

    def leave(self) -> int:
        if self._closed:
            return SB_ERR_NOT_OPEN
        return self._lib.sb_leave(self._handle)

    def enable_microphone(self) -> int:
        if self._closed:
            return SB_ERR_NOT_OPEN
        return self._lib.sb_enable_microphone(self._handle)

    def mute(self) -> int:
        if self._closed:
            return SB_ERR_NOT_OPEN
        return self._lib.sb_mute(self._handle)

    def send_microphone_frame(self, frame: bytes | bytearray) -> int:
        """Send one 1920-byte int16-LE frame; the native side also validates."""
        if self._closed:
            return SB_ERR_NOT_OPEN
        data = bytes(frame)
        if len(data) != SAMPLES_PER_FRAME * 2:
            return SB_ERR_INVALID_ARG
        buffer = (ctypes.c_int16 * SAMPLES_PER_FRAME).from_buffer_copy(data)
        return self._lib.sb_send_microphone(self._handle, buffer, SAMPLES_PER_FRAME)

    def status(self) -> dict | None:
        if self._closed or not self._handle:
            return None
        raw = self._lib.sb_status_json(self._handle)
        if not raw:
            return None
        try:
            text = ctypes.cast(raw, ctypes.c_char_p).value
            return parse_status(text.decode("utf-8", "replace") if text else None)
        finally:
            self._lib.sb_free_string(raw)

    def friends_json(self) -> tuple[list[dict] | None, int]:
        """Fetch the PSN friends list; ``(friends, code)``.

        ``friends`` is None on failure, when ``code`` explains why. The list
        blocks on a PSN round trip, so call it from a worker thread.
        """
        if self._closed or not self._handle:
            return None, SB_ERR_NOT_OPEN
        raw = ctypes.c_void_p()
        err = ctypes.c_char_p()
        try:
            code = self._lib.sb_friends_json(self._handle, ctypes.byref(raw),
                                             ctypes.byref(err))
        except AttributeError:
            # An older library without this symbol degrades like an error.
            return None, SB_ERR_INTERNAL
        if code != SB_OK or not raw:
            return None, code if code != SB_OK else SB_ERR_INTERNAL
        try:
            text = ctypes.cast(raw, ctypes.c_char_p).value
            friends = parse_friends(text.decode("utf-8", "replace") if text else None)
            return friends, SB_OK if friends is not None else SB_ERR_INTERNAL
        finally:
            self._lib.sb_free_string(raw)

    def invitations_json(self) -> tuple[list[dict] | None, int]:
        """Fetch incoming PSN invitations; ``(invitations, code)``.

        ``invitations`` is None on failure, when ``code`` explains why. The
        list blocks on a PSN round trip, so call it from a worker thread.
        """
        if self._closed or not self._handle:
            return None, SB_ERR_NOT_OPEN
        raw = ctypes.c_void_p()
        err = ctypes.c_char_p()
        try:
            code = self._lib.sb_invitations_json(self._handle, ctypes.byref(raw),
                                                 ctypes.byref(err))
        except AttributeError:
            # An older library without this symbol degrades like an error.
            return None, SB_ERR_INTERNAL
        if code != SB_OK or not raw:
            return None, code if code != SB_OK else SB_ERR_INTERNAL
        try:
            text = ctypes.cast(raw, ctypes.c_char_p).value
            invitations = parse_invitations(
                text.decode("utf-8", "replace") if text else None)
            return invitations, SB_OK if invitations is not None else SB_ERR_INTERNAL
        finally:
            self._lib.sb_free_string(raw)

    def start_party(self, *, bridge_only: bool = True) -> int:
        if self._closed:
            return SB_ERR_NOT_OPEN
        return self._lib.sb_start_party(self._handle, 1 if bridge_only else 0)

    def invite_friends(self, account_ids_csv: str) -> int:
        if self._closed:
            return SB_ERR_NOT_OPEN
        return self._lib.sb_invite_friends(self._handle,
                                           account_ids_csv.encode("utf-8"))

    def qr_sign_in_start(self, device_name: str | None = None) -> int:
        """Start the QR/code-approval sign-in on a native worker thread.

        The user approves a six-digit code on their phone; no password or
        NPSSO is needed. Returns at once — track progress with :meth:`qr_state`
        and stop with :meth:`qr_sign_in_cancel`. ``device_name`` is optional
        (``None`` keeps the library default); an unusable name fails with
        ``SB_ERR_INVALID_ARG`` before anything is sent. Starting does not
        disturb a current sign-in: another account is replaced only if the
        QR sign-in succeeds.
        """
        if self._closed:
            return SB_ERR_NOT_OPEN
        try:
            return self._lib.sb_qr_sign_in_start(
                self._handle,
                device_name.encode("utf-8") if device_name is not None else None)
        except AttributeError:
            # An older library without QR sign-in degrades like an error.
            return SB_ERR_INTERNAL

    def qr_sign_in_cancel(self) -> None:
        """Ask a running QR sign-in to stop; idempotent, never raises."""
        if self._closed:
            return
        try:
            self._lib.sb_qr_sign_in_cancel(self._handle)
        except AttributeError:
            pass  # An older library has nothing to cancel.

    def qr_state(self) -> tuple[dict | None, int]:
        """Current QR sign-in snapshot; ``(state, code)``.

        ``state`` is None on failure, when ``code`` explains why. This only
        reads bridge memory (no PSN round trip), so it is cheap enough to
        poll. The snapshot's ``user_code``/``approval_url`` are secrets for
        the signer only; ``active`` is false once the exchange ends, with
        the terminal ``step`` ("signed_in" or "failed") and ``failure`` kind
        then held for display.
        """
        if self._closed or not self._handle:
            return None, SB_ERR_NOT_OPEN
        raw = ctypes.c_void_p()
        err = ctypes.c_char_p()
        try:
            code = self._lib.sb_qr_state_json(self._handle, ctypes.byref(raw),
                                              ctypes.byref(err))
        except AttributeError:
            # An older library without this symbol degrades like an error.
            return None, SB_ERR_INTERNAL
        if code != SB_OK or not raw:
            return None, code if code != SB_OK else SB_ERR_INTERNAL
        try:
            text = ctypes.cast(raw, ctypes.c_char_p).value
            state = parse_qr_state(text.decode("utf-8", "replace") if text else None)
            return state, SB_OK if state is not None else SB_ERR_INTERNAL
        finally:
            self._lib.sb_free_string(raw)

    def accept_invitation(self, kind: str, session_id: str) -> int:
        """Accept one of the listed invitations; ``(kind, session_id)``.

        ``"party"`` joins the party's voice chat here (the same visit
        :meth:`join` starts); ``"game"`` commands the account's PS5 cloud
        console to join the session through PSN and blocks until it reports
        back (up to about a minute plus ten seconds). Run on a worker thread:
        both block for PSN round trips.
        """
        if self._closed:
            return SB_ERR_NOT_OPEN
        try:
            return self._lib.sb_accept_invitation(
                self._handle, kind.encode("utf-8"), session_id.encode("utf-8"))
        except AttributeError:
            # An older library without this symbol degrades like an error.
            return SB_ERR_INTERNAL

    def close(self) -> None:
        if not self._closed and self._handle:
            self._lib.sb_close(self._handle)
        self._handle = None
        self._closed = True
        self._trampolines.clear()

    def __enter__(self) -> "SquadBridge":
        return self

    def __exit__(self, *_exc) -> None:
        self.close()


def load(library_path=None, *, on_status=None, on_playback=None):
    """Convenience: ``(bridge, None)`` or ``(None, reason)``."""
    return SquadBridge.try_open(library_path, on_status=on_status,
                                on_playback=on_playback)