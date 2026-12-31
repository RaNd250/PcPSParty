import io
import unittest
import wave
from pcpsparty.demo_session import DemoSession
from pcpsparty.feature_gates import live_capabilities
from pcpsparty.speaker_test import play_test_tone


class LocalSessionSpeakerTests(unittest.TestCase):
    def test_confirm_expiry_signout_and_no_live_capabilities(self):
        now = [100]
        session = DemoSession(lambda: now[0])
        self.assertFalse(session.confirm())
        session.authorize()
        self.assertEqual(session.state, "confirm")
        self.assertTrue(session.confirm())
        self.assertEqual(session.state, "signed-in")
        self.assertFalse(live_capabilities())
        now[0] += 60
        self.assertEqual(session.state, "expired")
        self.assertFalse(session.confirm())
        session.sign_out()
        self.assertEqual(session.state, "signed-out")

    def test_pcm_is_one_short_generated_tone(self):
        played = []
        play_test_tone(played.append)
        self.assertEqual(len(played), 1)
        with wave.open(io.BytesIO(played[0]), "rb") as w:
            self.assertEqual((w.getnchannels(), w.getsampwidth(), w.getframerate()), (1, 2, 16000))
            self.assertEqual(w.getnframes(), 4000)
            raw = w.readframes(4000)
        self.assertEqual(raw[:2], b"\0\0")
        self.assertEqual(raw[-2:], b"\0\0")
