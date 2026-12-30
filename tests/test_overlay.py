import unittest
from pcpsparty.model import Party
from pcpsparty.overlay import overlay_lines, corner_position, DesktopOverlay


class OverlayTests(unittest.TestCase):
    def test_idle_and_room_state(self):
        p = Party()
        self.assertIn("Offline demo", overlay_lines(p)[0])
        self.assertIn("inactive", overlay_lines(p)[-1])
        p.join("Weekend party")
        lines = overlay_lines(p)
        self.assertIn("active (simulated)", lines[2])
        self.assertIn("Alex (mock)", lines[3])
        p.toggle_mute()
        self.assertIn("muted", overlay_lines(p)[2])
        p.toggle_mute()
        p.select_mic_mode("ptt")
        self.assertIn("idle", overlay_lines(p)[2])
        p.press_ptt()
        self.assertIn("active (simulated)", overlay_lines(p)[2])
        p.leave()
        self.assertIn("inactive", overlay_lines(p)[-1])

    def test_corners_and_small_work_area(self):
        area = (0, 0, 1920, 1040)
        self.assertEqual(corner_position(area, (300, 100), "top-right"), (1604, 16))
        self.assertEqual(corner_position(area, (300, 100), "bottom-left"), (16, 924))
        self.assertEqual(corner_position((10,20,100,100), (500,500), "bottom-right"), (10,20))

    def test_hide_idempotent(self):
        p = Party()
        overlay = DesktopOverlay(None, p)
        self.assertFalse(overlay.visible)
        class FakeWindow:
            calls = 0
            def destroy(self):
                self.calls += 1
        window = FakeWindow()
        overlay.window = window
        overlay.click_through = True
        overlay.hide()
        overlay.hide()
        self.assertEqual(window.calls, 1)
        self.assertFalse(overlay.visible)
        self.assertFalse(overlay.click_through)
        self.assertIsNone(overlay.text)
