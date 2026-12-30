import os
from pathlib import Path
import struct
import subprocess
import sys
import unittest
from unittest.mock import patch

from pcpsparty.opus_frames import (
    FRAME_SAMPLES, MAX_PACKET_BYTES, PCM_BYTES, OpusError, OpusFrames,
    validate_packet, validate_pcm,
)


def fixture(frame: int) -> bytes:
    """Bounded deterministic synthetic PCM, no microphone or audio file."""
    # A varied but reproducible integer test signal, not recorded speech/music.
    values = [
        (((i * 1103 + frame * 229) % 4096) - 2048) * 2
        for i in range(FRAME_SAMPLES)
    ]
    return struct.pack(f"<{FRAME_SAMPLES}h", *values)


class FrameValidationTests(unittest.TestCase):
    def test_exact_pcm(self):
        validate_pcm(fixture(0))
        for value in (b"", bytes(PCM_BYTES - 2), bytes(PCM_BYTES + 2)):
            with self.assertRaises(ValueError):
                validate_pcm(value)
        with self.assertRaises(TypeError):
            validate_pcm(bytearray(PCM_BYTES))

    def test_packet_bounds(self):
        for value in (None, b"x", bytes(MAX_PACKET_BYTES)):
            validate_packet(value)
        for value in (b"", bytes(MAX_PACKET_BYTES + 1)):
            with self.assertRaises(ValueError):
                validate_packet(value)
        with self.assertRaises(TypeError):
            validate_packet("not a packet")

    def test_import_never_loads_implicitly(self):
        code = ("from unittest.mock import patch; "
                "p = patch('ctypes.CDLL'); load = p.start(); "
                "import pcpsparty.opus_frames; load.assert_not_called(); p.stop()")
        subprocess.run([sys.executable, '-c', code], check=True, timeout=5)

    def test_relative_path_rejected(self):
        with patch("pcpsparty.opus_frames.C.CDLL") as load:
            with self.assertRaises(ValueError):
                OpusFrames("opus.dll")
            load.assert_not_called()

    def test_missing_absolute_path_fails_before_load(self):
        missing = Path.cwd() / "not-installed-opus-library.invalid"
        self.assertFalse(missing.exists())
        with patch("pcpsparty.opus_frames.C.CDLL") as load:
            with self.assertRaises(FileNotFoundError):
                OpusFrames(missing)
            load.assert_not_called()


@unittest.skipUnless(
    os.environ.get("PCPSPARTY_TEST_OPUS_LIBRARY"),
    "explicit trusted test library path not supplied",
)
class NativeCodecSmokeTests(unittest.TestCase):
    def setUp(self):
        self.codec = OpusFrames(os.environ["PCPSPARTY_TEST_OPUS_LIBRARY"])
        self.addCleanup(self.codec.close)

    def test_roundtrip_many_frames(self):
        self.assertTrue(self.codec.version.startswith("libopus"))
        total_energy = 0
        for frame in range(8):
            packet = self.codec.encode(fixture(frame))
            self.assertTrue(1 <= len(packet) <= MAX_PACKET_BYTES)
            decoded = self.codec.decode(packet)
            self.assertEqual(len(decoded), PCM_BYTES)
            # Opus is lossy; bit-exact equality with input is not expected.
            total_energy += sum(abs(v) for v in struct.unpack(f"<{FRAME_SAMPLES}h", decoded))
        self.assertGreater(total_energy, 0)

    def test_loss_then_recovery(self):
        self.codec.decode(self.codec.encode(fixture(0)))
        self.codec.encode(fixture(1))  # deliberately discard one frame
        self.assertEqual(len(self.codec.decode(None)), PCM_BYTES)
        recovered = self.codec.decode(self.codec.encode(fixture(2)))
        self.assertEqual(len(recovered), PCM_BYTES)
        self.assertTrue(any(struct.unpack(f"<{FRAME_SAMPLES}h", recovered)))

    def test_empty_packet_not_loss_and_invalid_duration_packet(self):
        with self.assertRaises(ValueError):
            self.codec.decode(b"")
        with self.assertRaises((ValueError, OpusError)):
            self.codec.decode(b"\xff")
        self.assertEqual(len(self.codec.decode(self.codec.encode(fixture(0)))), PCM_BYTES)

    def test_close_twice_and_use_after_close(self):
        self.codec.close()
        self.codec.close()
        with self.assertRaises(RuntimeError):
            self.codec.encode(fixture(0))
        with self.assertRaises(RuntimeError):
            self.codec.decode(None)

    def test_context_manager_releases_state(self):
        with OpusFrames(os.environ["PCPSPARTY_TEST_OPUS_LIBRARY"]) as codec:
            self.assertEqual(len(codec.decode(codec.encode(fixture(1)))), PCM_BYTES)
        with self.assertRaises(RuntimeError):
            codec.decode(None)


if __name__ == "__main__":
    unittest.main()
