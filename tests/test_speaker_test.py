"""Speaker test-tone generation. Offline: a fake player records the PCM."""
import io
import unittest
import wave

from pcpsparty.speaker_test import play_test_tone


class SpeakerToneTests(unittest.TestCase):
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


if __name__ == "__main__":
    unittest.main()