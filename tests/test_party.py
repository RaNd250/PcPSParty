import unittest
from pcpsparty.model import Party


class PartyTests(unittest.TestCase):
    def setUp(self):
        self.party = Party()

    def test_initial_state(self):
        self.assertIsNone(self.party.room)
        self.assertEqual(self.party.participants, ())
        self.assertFalse(self.party.press_ptt())

    def test_create_join_leave(self):
        name = self.party.create(" My room ")
        self.assertEqual(name, "My room")
        self.party.join(name)
        self.assertEqual(self.party.participants, ("You (local)",))
        self.party.leave()
        self.assertIsNone(self.party.room)

    def test_open_mic_default_and_focus(self):
        self.assertEqual(self.party.mic_mode, "open")
        self.assertFalse(self.party.mic_active)
        self.party.join("Weekend party")
        self.assertTrue(self.party.mic_active)
        self.assertFalse(self.party.press_ptt())
        self.party.focus_lost()
        self.assertTrue(self.party.mic_active)
        self.party.toggle_mute()
        self.assertFalse(self.party.mic_active)
        self.party.toggle_mute()
        self.assertTrue(self.party.mic_active)
        self.party.leave()
        self.assertFalse(self.party.mic_active)
        self.party.join("Game night")
        self.assertTrue(self.party.mic_active)

    def test_mode_switch_and_mute_persist(self):
        self.party.join("Weekend party")
        self.party.select_mic_mode("ptt")
        self.assertFalse(self.party.mic_active)
        self.assertTrue(self.party.press_ptt())
        self.assertTrue(self.party.mic_active)
        self.party.select_mic_mode("open")
        self.assertFalse(self.party.ptt_held)
        self.assertTrue(self.party.mic_active)
        self.party.toggle_mute()
        self.party.leave()
        self.party.join("Game night")
        self.assertFalse(self.party.mic_active)
        self.party.toggle_mute()
        self.assertTrue(self.party.mic_active)
        with self.assertRaises(ValueError):
            self.party.select_mic_mode("unknown")

    def test_validation(self):
        for name in ("", " " * 4, "x" * 41, "weekend PARTY"):
            with self.assertRaises(ValueError):
                self.party.create(name)
        with self.assertRaises(ValueError):
            self.party.join("missing")
        with self.assertRaises(ValueError):
            self.party.send("not joined")

    def test_messages_are_local_and_room_specific(self):
        self.party.join("Weekend party")
        message = self.party.send(" hello ")
        self.assertEqual(message.author, "You (local)")
        self.assertEqual(message.text, "hello")
        with self.assertRaises(ValueError):
            self.party.send(" ")
        with self.assertRaises(ValueError):
            self.party.send("x" * 501)
        self.party.join("Game night")
        self.assertEqual(self.party.room.messages, [])
        self.party.join("Weekend party")
        self.assertEqual(self.party.room.messages, [message])

    def test_participant_labels(self):
        self.party.join("Weekend party")
        self.assertEqual(self.party.participants, ("You (local)", "Alex (mock)", "Sam (mock)"))

    def test_ptt_release_and_focus_loss(self):
        self.party.select_mic_mode("ptt")
        self.party.join("Weekend party")
        self.assertTrue(self.party.press_ptt())
        self.party.release_ptt()
        self.assertFalse(self.party.ptt_held)
        self.assertTrue(self.party.press_ptt())
        self.party.focus_lost()
        self.assertFalse(self.party.ptt_held)

    def test_muting_releases_and_blocks_ptt(self):
        self.party.select_mic_mode("ptt")
        self.party.join("Weekend party")
        self.assertTrue(self.party.press_ptt())
        self.party.toggle_mute()
        self.assertFalse(self.party.ptt_held)
        self.assertFalse(self.party.press_ptt())
        self.party.toggle_mute()
        self.assertTrue(self.party.press_ptt())

    def test_room_transitions_release_ptt(self):
        self.party.select_mic_mode("ptt")
        self.party.join("Weekend party")
        self.assertTrue(self.party.press_ptt())
        self.party.join("Game night")
        self.assertFalse(self.party.ptt_held)
        self.assertTrue(self.party.press_ptt())
        self.party.leave()
        self.assertFalse(self.party.ptt_held)


if __name__ == "__main__":
    unittest.main()
