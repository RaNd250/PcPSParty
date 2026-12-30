"""Explicit, hash-checked loader for the synthetic-only SquadDock audio QA."""
import argparse
import ctypes
import hashlib
import hmac
import json
from pathlib import Path
import re


ABI_VERSION = 1
MAX_LIBRARY_BYTES = 64 * 1024 * 1024


class ProbeError(RuntimeError):
    """The offline binary is missing, unverified, or its self-test failed."""


class _Result(ctypes.Structure):
    _fields_ = [
        ("abi_version", ctypes.c_uint32),
        ("frames", ctypes.c_uint32),
        ("encoded_bytes", ctypes.c_uint32),
        ("decoded_samples", ctypes.c_uint32),
        ("concealed_samples", ctypes.c_uint32),
        ("silence_detected", ctypes.c_uint32),
        ("voice_detected", ctypes.c_uint32),
        ("decoded_nonzero_samples", ctypes.c_uint32),
    ]


def verified_library(path, expected_sha256):
    """Require a known digest and explicit absolute library path; no auto-search."""
    if not isinstance(expected_sha256, str) or not re.fullmatch(r"[a-fA-F0-9]{64}", expected_sha256):
        raise ProbeError("Supply the SHA-256 from the trusted local build.")
    candidate = Path(path)
    if not candidate.is_absolute():
        raise ProbeError("Use an explicit absolute native-library path.")
    try:
        # Resolve to an exact path and refuse oversized/non-regular inputs.
        resolved = candidate.resolve(strict=True)
        if not resolved.is_file() or not (0 < resolved.stat().st_size <= MAX_LIBRARY_BYTES):
            raise ProbeError("Native-library file is missing or outside size limits.")
        with resolved.open("rb") as file:
            actual = hashlib.file_digest(file, "sha256").hexdigest()
    except OSError as exc:
        raise ProbeError("Native-library file could not be read.") from exc
    if not hmac.compare_digest(actual, expected_sha256.lower()):
        raise ProbeError("Native-library SHA-256 does not match; loading refused.")
    return resolved


def run_probe(path, expected_sha256):
    """Load only the selected self-built binary and run its generated-tone test."""
    path = verified_library(path, expected_sha256)
    try:
        library = ctypes.CDLL(str(path))
        abi = library.sd_audio_abi_version
        abi.argtypes = []
        abi.restype = ctypes.c_uint32
        if abi() != ABI_VERSION:
            raise ProbeError("Unsupported native audio ABI.")
        version = library.sd_audio_opus_version
        version.argtypes = []
        version.restype = ctypes.c_char_p
        probe = library.sd_audio_run_probe
        probe.argtypes = [ctypes.c_uint32, ctypes.c_uint32, ctypes.POINTER(_Result)]
        probe.restype = ctypes.c_int
        result = _Result()
        if probe(ABI_VERSION, ctypes.sizeof(result), ctypes.byref(result)) != 0:
            raise ProbeError("Synthetic native audio round-trip failed.")
        if (
            result.abi_version != ABI_VERSION
            or result.frames != 50
            or not 1 <= result.encoded_bytes <= 20000
            or result.decoded_samples != 48000
            or result.concealed_samples != 960
            or result.silence_detected != 1
            or result.voice_detected != 1
            or not 1 <= result.decoded_nonzero_samples <= result.decoded_samples
        ):
            raise ProbeError("Unexpected synthetic native audio metrics.")
        version_bytes = version()
        if not isinstance(version_bytes, bytes) or not 1 <= len(version_bytes) <= 128:
            raise ProbeError("Native Opus version is unavailable.")
        codec = version_bytes.decode("ascii")
    except (OSError, AttributeError, UnicodeError) as exc:
        raise ProbeError("Native audio library could not be loaded or validated.") from exc

    return {
        "status": "synthetic-only",
        "abi_version": result.abi_version,
        "codec": codec,
        "frames": result.frames,
        "encoded_bytes": result.encoded_bytes,
        "decoded_samples": result.decoded_samples,
        "concealed_samples": result.concealed_samples,
        "silence_detected": bool(result.silence_detected),
        "voice_detected": bool(result.voice_detected),
        "decoded_nonzero_samples": result.decoded_nonzero_samples,
        "microphone_open": False,
        "peer_transport": False,
        "psn_connected": False,
    }


def main():
    parser = argparse.ArgumentParser(description="Synthetic-only native voice QA; no PSN or microphone.")
    parser.add_argument("--library", required=True, help="Absolute path to the trusted, locally built library")
    parser.add_argument("--sha256", required=True, help="Expected digest from that build")
    args = parser.parse_args()
    try:
        result = run_probe(args.library, args.sha256)
    except ProbeError as exc:
        parser.exit(1, f"Offline probe failed: {exc}\n")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
