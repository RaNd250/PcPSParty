"""Loader guards tested with dummy files; no native, audio or network access."""
import ctypes
import hashlib
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from probe import ABI_VERSION, ProbeError, _Result, run_probe, verified_library


class LoaderTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.file = Path(self.temp.name) / "dummy-library"
        self.file.write_bytes(b"synthetic test fixture")
        self.sha = hashlib.sha256(self.file.read_bytes()).hexdigest()

    def test_hash_and_absolute_path_gate(self):
        self.assertEqual(verified_library(self.file, self.sha), self.file.resolve())
        for path, digest in (("relative", self.sha), (self.file, "not-a-hash"), (self.file, "0" * 64)):
            with self.subTest(path=path, digest=digest), patch("probe.ctypes.CDLL") as load:
                with self.assertRaises(ProbeError):
                    run_probe(path, digest)
                load.assert_not_called()

    def test_missing_binary_fails_closed(self):
        with patch("probe.ctypes.CDLL") as load, self.assertRaises(ProbeError):
            run_probe(self.file.with_name("absent"), self.sha)
        load.assert_not_called()

    def test_wrong_abi_never_runs_probe(self):
        with patch("probe.ctypes.CDLL") as load:
            load.return_value.sd_audio_abi_version.return_value = 999
            with self.assertRaisesRegex(ProbeError, "ABI"):
                run_probe(self.file, self.sha)
            load.return_value.sd_audio_run_probe.assert_not_called()

    def test_failed_or_invalid_native_result(self):
        with patch("probe.ctypes.CDLL") as load:
            lib = load.return_value
            lib.sd_audio_abi_version.return_value = ABI_VERSION
            lib.sd_audio_run_probe.return_value = 3
            with self.assertRaisesRegex(ProbeError, "round-trip"):
                run_probe(self.file, self.sha)
            lib.sd_audio_run_probe.return_value = 0  # output left zeroed
            with self.assertRaisesRegex(ProbeError, "metrics"):
                run_probe(self.file, self.sha)

    def test_success_reports_only_synthetic_metrics(self):
        def fake_probe(abi, size, pointer):
            self.assertEqual(abi, ABI_VERSION)
            self.assertEqual(size, ctypes.sizeof(_Result))
            result = ctypes.cast(pointer, ctypes.POINTER(_Result)).contents
            result.abi_version = ABI_VERSION
            result.frames = 50
            result.encoded_bytes = 5000
            result.decoded_samples = 48000
            result.concealed_samples = 960
            result.silence_detected = result.voice_detected = 1
            result.decoded_nonzero_samples = 45000
            return 0

        with patch("probe.ctypes.CDLL") as load:
            lib = load.return_value
            lib.sd_audio_abi_version.return_value = ABI_VERSION
            lib.sd_audio_run_probe.side_effect = fake_probe
            lib.sd_audio_opus_version.return_value = b"libopus test"
            metrics = run_probe(self.file, self.sha)
        self.assertEqual(metrics["status"], "synthetic-only")
        self.assertFalse(metrics["psn_connected"])
        self.assertFalse(metrics["peer_transport"])
        self.assertFalse(metrics["microphone_open"])
        self.assertEqual(metrics["decoded_samples"], 48000)


if __name__ == "__main__":
    unittest.main()
