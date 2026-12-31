"""Offline tests for the party-voice QA harness.

No network, no credentials, no native library: the harness must fail closed
with exit code 5 when the bridge is missing, and must never print the NPSSO.
"""
import io
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from pcpsparty import party_qa, squadbridge


class BridgeUnavailableTests(unittest.TestCase):
    def test_missing_library_fails_closed(self):
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp) / "party-qa.wav"
            stdin = mock.patch.object(sys, "stdin", io.StringIO("irrelevant\n"))
            with stdin, mock.patch("sys.stderr", new_callable=io.StringIO) as err:
                code = party_qa.main([
                    "--party-id", "1", "--seconds", "1",
                    "--out", str(out), "--library", "/nonexistent/squaddock.so",
                    "--npsso-stdin"])
            self.assertEqual(code, 5)
            self.assertIn("bridge unavailable", err.getvalue())

    def test_no_npsso_prompt_when_bridge_missing(self):
        """The bridge check must come before any credential input."""
        with mock.patch.object(party_qa, "_read_npsso",
                               side_effect=AssertionError("prompted without a bridge")), \
             mock.patch("sys.stderr", new_callable=io.StringIO):
            code = party_qa.main([
                "--party-id", "1", "--library", "/nonexistent/squaddock.so",
                "--npsso-stdin"])
        self.assertEqual(code, 5)


class NpssoInputTests(unittest.TestCase):
    def test_stdin_is_stripped(self):
        with mock.patch.object(sys, "stdin", io.StringIO("  token123\n")):
            self.assertEqual(party_qa._read_npsso(from_stdin=True), "token123")

    def test_prompt_is_hidden_and_stripped(self):
        with mock.patch.object(party_qa.getpass, "getpass",
                               return_value=" token123\n") as prompt:
            self.assertEqual(party_qa._read_npsso(from_stdin=False), "token123")
        prompt.assert_called_once()

    def test_empty_rejected(self):
        with mock.patch.object(sys, "stdin", io.StringIO("   \n")):
            with self.assertRaises(ValueError):
                party_qa._read_npsso(from_stdin=True)


class WavRecorderTests(unittest.TestCase):
    def test_records_and_reports_bytes(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "out.wav"
            recorder = party_qa._WavRecorder(path)
            recorder(b"\x01\x02" * squadbridge.SAMPLES_PER_FRAME)
            recorder(b"")
            self.assertEqual(recorder.received_bytes, squadbridge.SAMPLES_PER_FRAME * 2)
            recorder.close()
            import wave
            with wave.open(str(path), "rb") as wav:
                self.assertEqual(wav.getnchannels(), 1)
                self.assertEqual(wav.getsampwidth(), 2)
                self.assertEqual(wav.getframerate(), 48000)
                self.assertEqual(wav.getnframes(), squadbridge.SAMPLES_PER_FRAME)


if __name__ == "__main__":
    unittest.main()