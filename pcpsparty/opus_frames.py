"""Optional offline Opus frame adapter; no devices, files of audio or transport.

This module never discovers or loads a native library at import time. A caller
must explicitly provide a trusted, locally installed library's absolute path.
"""

from __future__ import annotations

import ctypes as C
import os
from pathlib import Path
import struct
from threading import RLock

SAMPLE_RATE = 48_000
CHANNELS = 1
FRAME_MS = 20
FRAME_SAMPLES = SAMPLE_RATE * FRAME_MS // 1000
PCM_BYTES = FRAME_SAMPLES * 2
MAX_PACKET_BYTES = 1275
_APPLICATION_VOIP = 2048
_PCM_FORMAT = f"<{FRAME_SAMPLES}h"


class OpusError(RuntimeError):
    """The installed native codec rejected an operation."""


def validate_pcm(pcm: bytes) -> None:
    if not isinstance(pcm, bytes):
        raise TypeError("PCM must be bytes (signed 16-bit little-endian)")
    if len(pcm) != PCM_BYTES:
        raise ValueError(f"PCM must contain exactly {FRAME_SAMPLES} mono samples")


def validate_packet(packet: bytes | None) -> None:
    if packet is None:  # explicit loss indication, not an empty packet
        return
    if not isinstance(packet, bytes):
        raise TypeError("packet must be bytes or None for a lost frame")
    if not 1 <= len(packet) <= MAX_PACKET_BYTES:
        raise ValueError("packet size is outside this fixed-frame adapter's bounds")


def _load_library(path: str | os.PathLike[str]) -> C.CDLL:
    supplied = Path(path)
    if not supplied.is_absolute():
        raise ValueError("an explicit absolute trusted Opus library path is required")
    if os.name == "nt" and supplied.drive.startswith("\\\\"):
        raise ValueError("network library paths are not supported")
    resolved = supplied.resolve(strict=True)
    if not resolved.is_file():
        raise ValueError("Opus library path must identify a regular file")
    if os.name == "nt":
        if resolved.drive.startswith("\\\\"):
            raise ValueError("network library paths are not supported")
        # LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32:
        # avoid current directory, PATH, and arbitrary implicit DLL search.
        lib = C.CDLL(str(resolved), winmode=0x100 | 0x800)
    else:
        lib = C.CDLL(str(resolved), mode=C.RTLD_LOCAL)
    return lib


def _bind(lib: C.CDLL) -> None:
    byte_ptr = C.POINTER(C.c_ubyte)
    pcm_ptr = C.POINTER(C.c_int16)
    int_ptr = C.POINTER(C.c_int)
    signatures = {
        "opus_encoder_create": ([C.c_int32, C.c_int, C.c_int, int_ptr], C.c_void_p),
        "opus_encoder_destroy": ([C.c_void_p], None),
        "opus_decoder_create": ([C.c_int32, C.c_int, int_ptr], C.c_void_p),
        "opus_decoder_destroy": ([C.c_void_p], None),
        "opus_encode": ([C.c_void_p, pcm_ptr, C.c_int, byte_ptr, C.c_int32], C.c_int32),
        "opus_decode": ([C.c_void_p, byte_ptr, C.c_int32, pcm_ptr, C.c_int, C.c_int], C.c_int),
        "opus_packet_get_nb_samples": ([byte_ptr, C.c_int32, C.c_int32], C.c_int),
        "opus_get_version_string": ([], C.c_char_p),
    }
    for name, (args, result) in signatures.items():
        fn = getattr(lib, name)
        fn.argtypes = args
        fn.restype = result


class OpusFrames:
    """One encoder/decoder pair for serialized, fixed 20 ms local frames.

    Pass bytes containing exactly 960 signed 16-bit little-endian samples.
    decode(None) requests one 20 ms packet-loss concealment frame.
    Use a context manager or close() to release native states.
    Separate streams require separate instances; no jitter/transport/device
    logic is implemented here.
    """

    def __init__(self, library_path: str | os.PathLike[str]) -> None:
        self._lock = RLock()
        self._encoder = None
        self._decoder = None
        self._lib = _load_library(library_path)
        _bind(self._lib)
        try:
            error = C.c_int()
            self._encoder = self._lib.opus_encoder_create(
                SAMPLE_RATE, CHANNELS, _APPLICATION_VOIP, C.byref(error)
            )
            if error.value != 0 or not self._encoder:
                raise OpusError(f"encoder create failed ({error.value})")
            error = C.c_int()
            self._decoder = self._lib.opus_decoder_create(
                SAMPLE_RATE, CHANNELS, C.byref(error)
            )
            if error.value != 0 or not self._decoder:
                raise OpusError(f"decoder create failed ({error.value})")
        except BaseException:
            self.close()
            raise

    @property
    def version(self) -> str:
        value = self._lib.opus_get_version_string()
        if not value:
            raise OpusError("codec version unavailable")
        return value.decode("ascii", errors="replace")

    def _require_open(self) -> None:
        if not self._encoder or not self._decoder:
            raise RuntimeError("codec state is closed")

    def encode(self, pcm: bytes) -> bytes:
        validate_pcm(pcm)
        with self._lock:
            self._require_open()
            # struct explicitly defines little-endian samples even on a host
            # whose c_int16 representation is native-endian.
            samples = (C.c_int16 * FRAME_SAMPLES)(*struct.unpack(_PCM_FORMAT, pcm))
            packet = (C.c_ubyte * MAX_PACKET_BYTES)()
            count = self._lib.opus_encode(
                self._encoder, samples, FRAME_SAMPLES, packet, MAX_PACKET_BYTES
            )
            if not 1 <= count <= MAX_PACKET_BYTES:
                raise OpusError(f"encode length/error ({count})")
            return bytes(packet[:count])

    def decode(self, packet: bytes | None) -> bytes:
        validate_packet(packet)
        with self._lock:
            self._require_open()
            payload = None
            size = 0
            if packet is not None:
                size = len(packet)
                payload = (C.c_ubyte * size).from_buffer_copy(packet)
                duration = self._lib.opus_packet_get_nb_samples(
                    payload, size, SAMPLE_RATE
                )
                if duration < 0:
                    raise OpusError(f"invalid Opus packet ({duration})")
                if duration != FRAME_SAMPLES:
                    raise ValueError("only one 20 ms decoded frame is supported")
            samples = (C.c_int16 * FRAME_SAMPLES)()
            count = self._lib.opus_decode(
                self._decoder, payload, size, samples, FRAME_SAMPLES, 0
            )
            if count != FRAME_SAMPLES:
                raise OpusError(f"decode sample count/error ({count})")
            return struct.pack(_PCM_FORMAT, *samples)

    def close(self) -> None:
        with self._lock:
            if self._encoder:
                self._lib.opus_encoder_destroy(self._encoder)
                self._encoder = None
            if self._decoder:
                self._lib.opus_decoder_destroy(self._decoder)
                self._decoder = None

    def __enter__(self) -> OpusFrames:
        with self._lock:
            self._require_open()
        return self

    def __exit__(self, exc_type, exc_value, traceback) -> None:
        self.close()
