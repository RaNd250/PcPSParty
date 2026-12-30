import unittest
from pcpsparty.model import Party
from pcpsparty.controller import ControllerEdges, MISC1, RIGHT_SHOULDER


class ControllerTests(unittest.TestCase):
    def setUp(self):
        self.party = Party()
        self.party.join("Weekend party")
        self.edges = ControllerEdges()

    def poll(self, mute=False, ptt=False, active=True, ptt_enabled=False):
        self.edges.update(self.party, active=active, mute_down=mute,
                          ptt_down=ptt, ptt_enabled=ptt_enabled)

    def test_sdl_button_constants(self):
        self.assertEqual(MISC1, 15)
        self.assertEqual(RIGHT_SHOULDER, 10)

    def test_mute_rising_edge_not_hold(self):
        self.poll()
        self.poll(mute=True)
        self.assertTrue(self.party.muted)
        self.poll(mute=True)
        self.assertTrue(self.party.muted)
        self.poll()
        self.poll(mute=True)
        self.assertFalse(self.party.muted)

    def test_stale_hold_on_enable_focus_or_reconnect(self):
        self.poll(mute=True)
        self.assertFalse(self.party.muted)
        self.poll(active=False, mute=True)
        self.poll(mute=True)
        self.assertFalse(self.party.muted)
        self.poll()
        self.poll(mute=True)
        self.assertTrue(self.party.muted)
        self.edges.reset(self.party)
        self.poll(mute=True)
        self.assertTrue(self.party.muted)

    def test_optional_ptt_and_disconnect_release(self):
        self.party.select_mic_mode("ptt")
        self.poll(ptt_enabled=True)
        self.poll(ptt=True, ptt_enabled=True)
        self.assertTrue(self.party.mic_active)
        self.edges.reset(self.party)
        self.assertFalse(self.party.mic_active)
        self.poll(ptt=True, ptt_enabled=True)
        self.assertFalse(self.party.mic_active)
        self.poll(ptt_enabled=True)
        self.poll(ptt=True, ptt_enabled=True)
        self.assertTrue(self.party.mic_active)
        self.poll(ptt_enabled=True)
        self.assertFalse(self.party.mic_active)

    def test_ptt_opt_in_and_mode_required(self):
        self.poll()
        self.poll(ptt=True)
        self.assertFalse(self.party.ptt_held)
        self.party.select_mic_mode("ptt")
        self.poll(ptt=True, ptt_enabled=False)
        self.assertFalse(self.party.ptt_held)
        self.poll(ptt=True, ptt_enabled=True)
        self.assertFalse(self.party.ptt_held)
        self.poll(ptt_enabled=True)
        self.poll(ptt=True, ptt_enabled=True)
        self.assertTrue(self.party.ptt_held)
        self.poll(ptt=True, ptt_enabled=False)
        self.assertFalse(self.party.ptt_held)

    def test_no_room_focus_or_background_actions(self):
        self.party.leave()
        self.poll()
        self.poll(mute=True)
        self.assertFalse(self.party.muted)
        self.party.join("Game night")
        self.poll(mute=True)
        self.assertFalse(self.party.muted)
        self.poll()
        self.poll(mute=True, active=False)
        self.assertFalse(self.party.muted)
