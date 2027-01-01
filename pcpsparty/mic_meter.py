"""One explicitly started Windows microphone level test, with no voice transport.

Only scalar peak levels leave this module. No raw bytes are copied out of
the short WinMM buffers, written to disk, played, or sent anywhere.
"""
import ctypes as c
import sys
from dataclasses import dataclass

RATE = 48_000
FRAMES = 1_920  # 40 ms
BUFFER_COUNT = 4
WAVE_MAPPER = 0xFFFFFFFF
WHDR_DONE = 1


class MicUnavailable(RuntimeError):
    """No usable Windows microphone or driver refused the operation."""


class MicCleanupError(MicUnavailable):
    """The device did not close; exit the application, never restart it."""


class WaveFormat(c.Structure):
    _pack_ = 1
    _fields_ = [
        ("wFormatTag", c.c_uint16), ("nChannels", c.c_uint16),
        ("nSamplesPerSec", c.c_uint32), ("nAvgBytesPerSec", c.c_uint32),
        ("nBlockAlign", c.c_uint16), ("wBitsPerSample", c.c_uint16),
        ("cbSize", c.c_uint16),
    ]


class WaveHeader(c.Structure):
    _fields_ = [
        ("lpData", c.c_void_p), ("dwBufferLength", c.c_uint32),
        ("dwBytesRecorded", c.c_uint32), ("dwUser", c.c_size_t),
        ("dwFlags", c.c_uint32), ("dwLoops", c.c_uint32),
        ("lpNext", c.c_void_p), ("reserved", c.c_size_t),
    ]


class WaveInCaps(c.Structure):
    # Byte-exact mirror of native WAVEINCAPSW / WAVEOUTCAPSW (mmsystem.h),
    # which end in dwSupport. waveIn/waveOutGetDevCapsW ignore cbSize and
    # always fill the whole 84-byte struct, so a buffer missing dwSupport
    # overflows the heap by 4 bytes per device (this omission crashed the
    # bridge-discovery glob with 0xC0000005 on real audio hardware).
    _fields_ = [
        ("wMid", c.c_uint16), ("wPid", c.c_uint16),
        ("vDriverVersion", c.c_uint32), ("szPname", c.c_uint16 * 32),
        ("dwFormats", c.c_uint32), ("wChannels", c.c_uint16),
        ("wReserved1", c.c_uint16), ("dwSupport", c.c_uint32),
    ]


def _load_winmm():
    if sys.platform != "win32":
        raise MicUnavailable("Local microphone test is available on Windows only.")
    try:
        # Windows system library, not an optional downloaded runtime.
        api = c.WinDLL("winmm.dll", winmode=0x800)  # LOAD_LIBRARY_SEARCH_SYSTEM32
        signatures = {
            "waveInOpen": [c.POINTER(c.c_void_p), c.c_uint32,
                           c.POINTER(WaveFormat), c.c_size_t, c.c_size_t, c.c_uint32],
            "waveInGetDevCapsW": [c.c_size_t, c.POINTER(WaveInCaps), c.c_uint32],
            "waveInPrepareHeader": [c.c_void_p, c.POINTER(WaveHeader), c.c_uint32],
            "waveInAddBuffer": [c.c_void_p, c.POINTER(WaveHeader), c.c_uint32],
            "waveInUnprepareHeader": [c.c_void_p, c.POINTER(WaveHeader), c.c_uint32],
            "waveInStart": [c.c_void_p], "waveInStop": [c.c_void_p],
            "waveInReset": [c.c_void_p], "waveInClose": [c.c_void_p],
        }
        for name, args in signatures.items():
            fn = getattr(api, name)
            fn.argtypes, fn.restype = args, c.c_uint32
        return api
    except (OSError, AttributeError) as exc:
        raise MicUnavailable("Windows microphone API unavailable.") from exc


@dataclass
class _Buffer:
    samples: object
    header: WaveHeader
    prepared: bool = False

    @classmethod
    def allocate(cls):
        samples = (c.c_int16 * FRAMES)()
        header = WaveHeader(lpData=c.addressof(samples), dwBufferLength=c.sizeof(samples))
        return cls(samples, header)

    def erase(self):
        c.memset(c.addressof(self.samples), 0, c.sizeof(self.samples))


# A failed close must not free memory a broken driver could still own.
# The diagnostic immediately exits the app if this ever happens, allowing
# Windows to reclaim the device and process memory.
_failed_closes = []


class WindowsMicMeter:
    def __init__(self, *, api=None):
        self.api = api if api is not None else _load_winmm()
        self.handle = c.c_void_p()
        self.buffers = []
        self.active = False
        self.failed_close = False

    def _checked(self, name, *args):
        result = getattr(self.api, name)(*args)
        if result:
            raise MicUnavailable(f"Microphone unavailable ({name}, Windows error {result}).")

    def _header_call(self, name, buffer):
        self._checked(name, self.handle, c.byref(buffer.header), c.sizeof(WaveHeader))

    def start(self):
        if self.handle.value or self.failed_close:
            raise MicUnavailable("Microphone session already open.")
        try:
            fmt = WaveFormat(1, 1, RATE, RATE * 2, 2, 16, 0)
            # CALLBACK_NULL: poll completed buffers, never register a thread callback.
            self._checked("waveInOpen", c.byref(self.handle), WAVE_MAPPER,
                          c.byref(fmt), 0, 0, 0)
            caps = WaveInCaps()
            self._checked("waveInGetDevCapsW", self.handle.value,
                          c.byref(caps), c.sizeof(caps))
            name = bytes(caps.szPname).decode("utf-16-le", errors="replace").split("\x00", 1)[0].strip()
            if not name:
                name = "Windows-selected recording input"
            self.buffers = [_Buffer.allocate() for _ in range(BUFFER_COUNT)]
            for buffer in self.buffers:
                self._header_call("waveInPrepareHeader", buffer)
                buffer.prepared = True
                self._header_call("waveInAddBuffer", buffer)
            self._checked("waveInStart", self.handle)
            self.active = True
            return name
        except Exception:
            self.close()
            raise

    def read_peak(self):
        """Return peak 0..1, or None when a block has not yet arrived."""
        if not self.active:
            raise MicUnavailable("Microphone test is stopped.")
        peak = None
        for buffer in self.buffers:
            header = buffer.header
            if not header.dwFlags & WHDR_DONE:
                continue
            # The driver owns a buffer until WHDR_DONE; never read it earlier.
            count = header.dwBytesRecorded
            if count > c.sizeof(buffer.samples) or count % 2:
                raise MicUnavailable("Unexpected microphone buffer size.")
            block_peak = max((abs(buffer.samples[i]) for i in range(count // 2)), default=0) / 32768
            peak = block_peak if peak is None else max(peak, block_peak)
            buffer.erase()
            header.dwBytesRecorded = 0
            self._header_call("waveInAddBuffer", buffer)
        return peak

    def close(self):
        self.active = False  # Never read or requeue after a stop request.
        if self.failed_close:
            raise MicCleanupError("Microphone driver did not close; the app must exit.")
        if not self.handle.value:
            return
        try:
            # Reset stops all input and marks pending buffers done.
            # If it fails, independently attempt Stop before closing.
            if self.api.waveInReset(self.handle):
                self.api.waveInStop(self.handle)
            for buffer in self.buffers:
                if buffer.prepared:
                    if not self.api.waveInUnprepareHeader(
                        self.handle, c.byref(buffer.header), c.sizeof(WaveHeader)
                    ):
                        buffer.prepared = False
                        buffer.erase()
            if self.api.waveInClose(self.handle):
                raise MicCleanupError("Microphone driver did not close; the app must exit.")
        except Exception as exc:
            self.failed_close = True
            _failed_closes.append(self)
            raise MicCleanupError("Microphone driver did not close; the app must exit.") from exc
        # The device is closed; no driver can still access these buffers.
        self.handle = c.c_void_p()
        for buffer in self.buffers:
            buffer.erase()
        self.buffers.clear()
