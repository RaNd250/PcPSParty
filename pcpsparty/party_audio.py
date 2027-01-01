"""Party voice audio I/O for the native squadbridge (research, P3).

Send path: a Windows microphone capture session re-frames the driver PCM
into 20 ms int16-LE mono 48 kHz frames and hands them to the native bridge
(``send_microphone_frame`` is documented thread-safe; the native side
serializes). Receive path: the native playback callback pushes into a
bounded sink and a writer thread drains it to the speakers.

Security: audio bytes travel only between the local capture device, the
native bridge and the local speaker. Nothing is logged, persisted or
echoed. Capture runs only inside an explicitly started session and stops
on mute/leave/exit; a failed device close is treated as fatal for the
backend (the app must restart), mirroring ``mic_meter``.

Threading: ``CapturePump`` and ``SpeakerSink`` own worker threads; their
``stop``/``close`` are synchronous so callers can guarantee no frames are
in flight before tearing the bridge down. The backends are injectable for
offline tests; the real ones are WinMM only and refuse elsewhere.
"""
from __future__ import annotations

import ctypes as c
import sys
import threading
import time
from collections import deque

from .mic_meter import (
    RATE, WAVE_MAPPER, WHDR_DONE, WaveFormat, WaveHeader, WaveInCaps,
)
from .squadbridge import SAMPLES_PER_FRAME

FRAME_BYTES = SAMPLES_PER_FRAME * 2  # 20 ms of int16 mono at 48 kHz
LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x800

CAPTURE_BUFFER_SAMPLES = SAMPLES_PER_FRAME  # 20 ms per driver buffer
CAPTURE_BUFFER_COUNT = 4
SPEAKER_BUFFER_SAMPLES = 4_800  # 100 ms per device buffer
SPEAKER_BUFFER_COUNT = 4
SINK_MAX_FRAMES = 25  # 500 ms of queued playback before dropping


class PartyAudioUnavailable(RuntimeError):
    """No usable device, the driver refused, or the session is dead."""


# --- Pure re-framing ------------------------------------------------------

class FramePump:
    """Re-frames an arbitrary even-byte PCM stream into fixed frames.

    ``feed`` takes a multiple of 2 bytes (int16 samples); backends validate
    that. Leftover bytes stay buffered until the next feed; ``reset`` drops
    them (a partial tail frame is never sent).
    """

    def __init__(self, frame_bytes: int = FRAME_BYTES) -> None:
        self._frame_bytes = frame_bytes
        self._carry = bytearray()

    def feed(self, data: bytes) -> list[bytes]:
        if not data:
            return []
        self._carry += data
        whole = len(self._carry) - len(self._carry) % self._frame_bytes
        frames = []
        if whole:
            frames = [bytes(self._carry[i:i + self._frame_bytes])
                      for i in range(0, whole, self._frame_bytes)]
            del self._carry[:whole]
        return frames

    @property
    def pending(self) -> int:
        return len(self._carry)

    def reset(self) -> None:
        self._carry.clear()


# --- Capture session (mic -> bridge) --------------------------------------

class CapturePump:
    """Runs one explicit capture session: backend -> FramePump -> frames.

    The worker thread only touches the backend and the frame callback, so
    the callback (a bridge send) may be called from it directly. Any error
    stops the session and is stored in ``error`` — the session is never
    silently restarted.
    """

    def __init__(self, backend, on_frame, *, poll_interval: float = 0.01) -> None:
        self._backend = backend
        self._on_frame = on_frame
        self._poll_interval = poll_interval
        self._pump = FramePump()
        self._stop = threading.Event()
        self._thread: threading.Thread | None = None
        self.error: str | None = None
        self._backend_stopped = False

    @property
    def running(self) -> bool:
        return self._thread is not None and self._thread.is_alive() \
            and not self._stop.is_set()

    def start(self) -> str:
        if self.running:
            raise PartyAudioUnavailable("capture session already running")
        if self._stop.is_set():
            raise PartyAudioUnavailable("capture session was stopped")
        name = self._backend.start()
        self._stop.clear()
        self.error = None
        self._thread = threading.Thread(target=self._run, daemon=True,
                                        name="squaddock-party-capture")
        self._thread.start()
        return name

    def _run(self) -> None:
        try:
            while not self._stop.is_set():
                data = self._backend.poll()
                if self._stop.is_set():
                    break
                for frame in self._pump.feed(data):
                    if self._stop.is_set():
                        return
                    self._on_frame(frame)
                self._stop.wait(self._poll_interval)
        except Exception as exc:
            self._stop.set()
            self.error = f"{type(exc).__name__}: {exc}"
        finally:
            # Stop capture on its own worker, even on a poll/callback
            # failure. Never close the device from another thread while
            # a poll is in flight. A later close still releases resources.
            self._stop.set()
            try:
                self._backend.stop()
                self._backend_stopped = True
            except Exception as exc:
                detail = f"capture stop failed: {type(exc).__name__}: {exc}"
                self.error = f"{self.error}; {detail}" if self.error else detail

    def stop(self) -> None:
        """Synchronously stop the worker; no frames are emitted afterwards."""
        self._stop.set()
        thread = self._thread
        if thread is not None and thread.is_alive():
            thread.join(timeout=1.0)
            if thread.is_alive():
                # Never touch the backend while a poll might still run.
                raise PartyAudioUnavailable(
                    "capture thread did not stop; restart the app")
        self._thread = None
        self._pump.reset()
        # A successful worker stop needs no duplicate driver call. If
        # it failed, retry after the worker joined; surface any failure.
        if not self._backend_stopped:
            self._backend.stop()
            self._backend_stopped = True

    def close(self) -> None:
        self.stop()
        self._backend.close()


# --- Playback session (bridge -> speakers) --------------------------------

class SpeakerSink:
    """Bounded party-playback sink: native callback -> queue -> speaker.

    ``push`` runs on the native playback thread and must never block: when
    the queue overflows, the oldest frames are dropped (real-time audio must
    not grow latency). ``written_frames``/``dropped_frames`` are monotonic
    diagnostics counters.
    """

    def __init__(self, backend, *, max_frames: int = SINK_MAX_FRAMES) -> None:
        self._backend = backend
        self._max_frames = max_frames
        self._queue: deque[bytes] = deque()
        self._lock = threading.Lock()
        self._data = threading.Event()
        self._stop = threading.Event()
        self._thread: threading.Thread | None = None
        self.written_frames = 0
        self.dropped_frames = 0
        self.error: str | None = None
        # Local speaker mute: while set, the writer emits silence so the
        # queue keeps draining and unmute resumes with fresh audio.
        self.muted = False

    @property
    def stopping(self) -> bool:
        return self._stop.is_set()

    def start(self) -> None:
        if self._thread is not None:
            raise PartyAudioUnavailable("speaker session already running")
        if self._stop.is_set():
            raise PartyAudioUnavailable("speaker session was stopped")
        self._backend.start()
        self._thread = threading.Thread(target=self._run, daemon=True,
                                        name="squaddock-party-speaker")
        self._thread.start()

    def push(self, data: bytes) -> None:
        if not data or self._stop.is_set():
            return
        with self._lock:
            while len(self._queue) >= self._max_frames:
                self._queue.popleft()
                self.dropped_frames += 1
            self._queue.append(data)
        self._data.set()

    def _run(self) -> None:
        try:
            while not self._stop.is_set():
                self._data.wait(0.05)
                self._data.clear()
                with self._lock:
                    if not self._queue:
                        continue
                    chunk = b"".join(self._queue)
                    self._queue.clear()
                if self.muted:
                    chunk = bytes(len(chunk))
                self._backend.write(chunk)
                self.written_frames += len(chunk) // FRAME_BYTES
        except Exception as exc:
            self.error = f"{type(exc).__name__}: {exc}"

    def stop(self) -> None:
        self._stop.set()
        self._data.set()
        thread = self._thread
        if thread is not None and thread.is_alive():
            thread.join(timeout=1.0)
            if thread.is_alive():
                # Driver write may still own the device buffers. Do not
                # close/unprepare them concurrently; retain for retry.
                raise PartyAudioUnavailable(
                    "speaker thread did not stop; retry or restart the app")
        self._thread = None
        with self._lock:
            self._queue.clear()

    def close(self) -> None:
        self.stop()
        self._backend.close()


# --- WinMM backends (Windows only) ----------------------------------------

def _load_winmm(names: dict) -> object:
    if sys.platform != "win32":
        raise PartyAudioUnavailable(
            "Party voice audio is available on Windows only.")
    try:
        api = c.WinDLL("winmm.dll", winmode=LOAD_LIBRARY_SEARCH_SYSTEM32)
        for name, (args, _) in names.items():
            fn = getattr(api, name)
            fn.argtypes, fn.restype = args, c.c_uint32
        return api
    except (OSError, AttributeError) as exc:
        raise PartyAudioUnavailable("Windows audio API unavailable.") from exc


_CAPTURE_API = {
    "waveInOpen": ([c.POINTER(c.c_void_p), c.c_uint32, c.POINTER(WaveFormat),
                    c.c_size_t, c.c_size_t, c.c_uint32], None),
    "waveInGetNumDevs": ([], None),
    "waveInGetDevCapsW": ([c.c_size_t, c.POINTER(WaveInCaps), c.c_uint32], None),
    "waveInPrepareHeader": ([c.c_void_p, c.POINTER(WaveHeader), c.c_uint32], None),
    "waveInAddBuffer": ([c.c_void_p, c.POINTER(WaveHeader), c.c_uint32], None),
    "waveInUnprepareHeader": ([c.c_void_p, c.POINTER(WaveHeader), c.c_uint32], None),
    "waveInStart": ([c.c_void_p], None),
    "waveInStop": ([c.c_void_p], None),
    "waveInReset": ([c.c_void_p], None),
    "waveInClose": ([c.c_void_p], None),
}

_SPEAKER_API = {
    "waveOutOpen": ([c.POINTER(c.c_void_p), c.c_uint32, c.POINTER(WaveFormat),
                     c.c_size_t, c.c_size_t, c.c_uint32], None),
    "waveOutGetNumDevs": ([], None),
    "waveOutGetDevCapsW": ([c.c_size_t, c.POINTER(WaveInCaps), c.c_uint32], None),
    "waveOutPrepareHeader": ([c.c_void_p, c.POINTER(WaveHeader), c.c_uint32], None),
    "waveOutUnprepareHeader": ([c.c_void_p, c.POINTER(WaveHeader), c.c_uint32], None),
    "waveOutWrite": ([c.c_void_p, c.POINTER(WaveHeader), c.c_uint32], None),
    "waveOutReset": ([c.c_void_p], None),
    "waveOutClose": ([c.c_void_p], None),
}


def _device_name(api, caps_fn: str, handle) -> str:
    # waveIn/waveOut caps share the WaveInCaps layout (wMid..wReserved1).
    caps = WaveInCaps()
    result = getattr(api, caps_fn)(handle.value, c.byref(caps), c.sizeof(caps))
    if result:
        raise PartyAudioUnavailable(f"audio device caps failed ({result}).")
    name = bytes(caps.szPname).decode("utf-16-le", errors="replace")
    name = name.split("\x00", 1)[0].strip()
    return name or "Windows-selected audio device"


_DEVICE_ENUM_API = {
    "waveInGetNumDevs": ([], None),
    "waveOutGetNumDevs": ([], None),
    "waveInGetDevCapsW": ([c.c_size_t, c.POINTER(WaveInCaps), c.c_uint32], None),
    "waveOutGetDevCapsW": ([c.c_size_t, c.POINTER(WaveInCaps), c.c_uint32], None),
}


def _enumerate_devices(caps_fn: str, num_fn: str) -> list[tuple[int, str]]:
    """MME device list as (device_id, name), in winmm order.

    Raises PartyAudioUnavailable off Windows or when the API is unusable;
    callers treat that as "no device choice" rather than a failure. A
    selection that goes stale (device unplugged) simply fails to open and
    surfaces its error like any other driver refusal.
    """
    api = _load_winmm(_DEVICE_ENUM_API)
    out: list[tuple[int, str]] = []
    for device_id in range(getattr(api, num_fn)()):
        caps = WaveInCaps()
        if getattr(api, caps_fn)(device_id, c.byref(caps), c.sizeof(caps)):
            continue
        name = bytes(caps.szPname).decode("utf-16-le", errors="replace")
        name = name.split("\x00", 1)[0].strip()
        if name:
            out.append((device_id, name))
    return out


def enumerate_mic_devices() -> list[tuple[int, str]]:
    """Every MME capture device the user can pick as the party microphone."""
    return _enumerate_devices("waveInGetDevCapsW", "waveInGetNumDevs")


def enumerate_speaker_devices() -> list[tuple[int, str]]:
    """Every MME playback device the user can pick as the party speaker."""
    return _enumerate_devices("waveOutGetDevCapsW", "waveOutGetNumDevs")


class _Buffer:
    __slots__ = ("samples", "header", "prepared", "written")

    def __init__(self, samples_count: int) -> None:
        self.samples = (c.c_int16 * samples_count)()
        self.header = WaveHeader(lpData=c.addressof(self.samples),
                                 dwBufferLength=c.sizeof(self.samples))
        self.prepared = False
        self.written = False


class WindowsMicCaptureBackend:
    """WinMM waveIn capture; ``poll`` drains completed buffers and requeues.

    A failed close marks the backend dead: the device may still own the
    buffers, so it must never be reused (the app restarts instead).
    """

    def __init__(self, *, api=None, device_id: int | None = None) -> None:
        self.api = api if api is not None else _load_winmm(_CAPTURE_API)
        self.device_id = device_id  # None: the system default (WAVE_MAPPER)
        self.handle = c.c_void_p()
        self.buffers: list[_Buffer] = []
        self.running = False
        self._dead = False

    @property
    def dead(self) -> bool:
        return self._dead

    def _checked(self, name: str, *args) -> None:
        result = getattr(self.api, name)(*args)
        if result:
            raise PartyAudioUnavailable(
                f"microphone capture unavailable ({name}, Windows error {result}).")

    def start(self) -> str:
        if self._dead:
            raise PartyAudioUnavailable(
                "microphone capture did not close cleanly; restart the app")
        if self.handle.value or self.running:
            raise PartyAudioUnavailable("microphone capture already open.")
        try:
            fmt = WaveFormat(1, 1, RATE, RATE * 2, 2, 16, 0)
            # CALLBACK_NULL: the pump polls completed buffers.
            device = WAVE_MAPPER if self.device_id is None else self.device_id
            self._checked("waveInOpen", c.byref(self.handle), device,
                          c.byref(fmt), 0, 0, 0)
            name = _device_name(self.api, "waveInGetDevCapsW", self.handle)
            self.buffers = [_Buffer(CAPTURE_BUFFER_SAMPLES)
                            for _ in range(CAPTURE_BUFFER_COUNT)]
            for buffer in self.buffers:
                self._checked("waveInPrepareHeader", self.handle,
                              c.byref(buffer.header), c.sizeof(WaveHeader))
                buffer.prepared = True
                self._checked("waveInAddBuffer", self.handle,
                              c.byref(buffer.header), c.sizeof(WaveHeader))
            self._checked("waveInStart", self.handle)
            self.running = True
            return name
        except Exception:
            self.close()
            raise

    def poll(self) -> bytes:
        if self._dead:
            raise PartyAudioUnavailable(
                "microphone capture did not close cleanly; restart the app")
        if not self.running:
            raise PartyAudioUnavailable("microphone capture is not running.")
        out = bytearray()
        for buffer in self.buffers:
            header = buffer.header
            if not header.dwFlags & WHDR_DONE:
                continue
            # The driver owns the buffer until WHDR_DONE; never read earlier.
            count = header.dwBytesRecorded
            if count > c.sizeof(buffer.samples) or count % 2:
                raise PartyAudioUnavailable("unexpected microphone buffer size.")
            out += c.string_at(header.lpData, count)
            c.memset(c.addressof(buffer.samples), 0, c.sizeof(buffer.samples))
            header.dwBytesRecorded = 0
            self._checked("waveInAddBuffer", self.handle,
                          c.byref(header), c.sizeof(WaveHeader))
        return bytes(out)

    def stop(self) -> None:
        self.running = False  # Never poll or requeue after a stop request.
        if self._dead or not self.handle.value:
            return
        self.api.waveInStop(self.handle)

    def close(self) -> None:
        self.running = False
        if self._dead:
            raise PartyAudioUnavailable(
                "microphone driver did not close; the app must exit.")
        if not self.handle.value:
            return
        try:
            if self.api.waveInReset(self.handle):
                self.api.waveInStop(self.handle)
            for buffer in self.buffers:
                if buffer.prepared:
                    if not self.api.waveInUnprepareHeader(
                        self.handle, c.byref(buffer.header), c.sizeof(WaveHeader)
                    ):
                        buffer.prepared = False
            if self.api.waveInClose(self.handle):
                raise PartyAudioUnavailable("close failed")
        except Exception as exc:
            self._dead = True
            raise PartyAudioUnavailable(
                "microphone driver did not close; the app must exit.") from exc
        self.handle = c.c_void_p()
        self.buffers = []


class WindowsSpeakerBackend:
    """WinMM waveOut playback with a small reusable buffer pool.

    ``write`` splits the chunk across free device buffers; when none frees
    up in time the piece is dropped (counted) instead of blocking the
    writer thread forever. A failed close marks the backend dead.
    """

    def __init__(self, *, api=None, device_id: int | None = None) -> None:
        self.api = api if api is not None else _load_winmm(_SPEAKER_API)
        self.device_id = device_id  # None: the system default (WAVE_MAPPER)
        self.handle = c.c_void_p()
        self.buffers: list[_Buffer] = []
        self.running = False
        self._dead = False
        self.dropped_pieces = 0

    @property
    def dead(self) -> bool:
        return self._dead

    def _checked(self, name: str, *args) -> None:
        result = getattr(self.api, name)(*args)
        if result:
            raise PartyAudioUnavailable(
                f"speaker playback unavailable ({name}, Windows error {result}).")

    def start(self) -> None:
        if self._dead:
            raise PartyAudioUnavailable(
                "speaker playback did not close cleanly; restart the app")
        if self.handle.value or self.running:
            raise PartyAudioUnavailable("speaker playback already open.")
        try:
            fmt = WaveFormat(1, 1, RATE, RATE * 2, 2, 16, 0)
            device = WAVE_MAPPER if self.device_id is None else self.device_id
            self._checked("waveOutOpen", c.byref(self.handle), device,
                          c.byref(fmt), 0, 0, 0)
            _device_name(self.api, "waveOutGetDevCapsW", self.handle)
            self.buffers = [_Buffer(SPEAKER_BUFFER_SAMPLES)
                            for _ in range(SPEAKER_BUFFER_COUNT)]
            for buffer in self.buffers:
                self._checked("waveOutPrepareHeader", self.handle,
                              c.byref(buffer.header), c.sizeof(WaveHeader))
                buffer.prepared = True
            self.running = True
        except Exception:
            self.close()
            raise

    def _free_buffer(self, timeout: float = 0.3):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            for buffer in self.buffers:
                if not buffer.written or buffer.header.dwFlags & WHDR_DONE:
                    return buffer
            time.sleep(0.005)
        return None

    def write(self, data: bytes) -> None:
        if self._dead:
            raise PartyAudioUnavailable(
                "speaker playback did not close cleanly; restart the app")
        if not self.running:
            raise PartyAudioUnavailable("speaker playback is not running.")
        if len(data) % 2:
            raise PartyAudioUnavailable("speaker chunk is not a whole sample.")
        step = SPEAKER_BUFFER_SAMPLES * 2
        for start in range(0, len(data), step):
            piece = data[start:start + step]
            buffer = self._free_buffer()
            if buffer is None:
                self.dropped_pieces += 1  # Bounded latency beats unbounded.
                continue
            # waveOut plays the whole buffer: zero it first so a short piece
            # never trails stale samples from an earlier write.
            c.memset(c.addressof(buffer.samples), 0, c.sizeof(buffer.samples))
            c.memmove(c.addressof(buffer.samples), piece, len(piece))
            buffer.header.dwBytesRecorded = 0
            self._checked("waveOutWrite", self.handle,
                          c.byref(buffer.header), c.sizeof(WaveHeader))
            buffer.written = True

    def stop(self) -> None:
        self.running = False
        if self._dead or not self.handle.value:
            return
        self.api.waveOutReset(self.handle)

    def close(self) -> None:
        self.running = False
        if self._dead:
            raise PartyAudioUnavailable(
                "speaker driver did not close; the app must exit.")
        if not self.handle.value:
            return
        try:
            self.api.waveOutReset(self.handle)
            for buffer in self.buffers:
                if buffer.prepared:
                    if not self.api.waveOutUnprepareHeader(
                        self.handle, c.byref(buffer.header), c.sizeof(WaveHeader)
                    ):
                        buffer.prepared = False
            if self.api.waveOutClose(self.handle):
                raise PartyAudioUnavailable("close failed")
        except Exception as exc:
            self._dead = True
            raise PartyAudioUnavailable(
                "speaker driver did not close; the app must exit.") from exc
        self.handle = c.c_void_p()
        self.buffers = []