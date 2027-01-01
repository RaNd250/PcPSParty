import unittest
from pcpsparty.overlay import (
    overlay_lines, member_label, initials, decode_avatar,
    corner_position, DesktopOverlay,
)


class OverlayLinesTests(unittest.TestCase):
    def test_signed_out(self):
        self.assertIn("Signed out", overlay_lines(None)[0])
        self.assertIn("Signed out", overlay_lines({})[0])
        self.assertIn("Signed out", overlay_lines({"signed_in": False})[0])

    def test_signed_in_without_party(self):
        lines = overlay_lines({"signed_in": True})
        self.assertIn("not in a party", lines[0])

    def test_live_party_header(self):
        state = {"signed_in": True, "microphone_enabled": True, "party": {
            "party_id": "p1", "stage": "live", "microphone_muted": False}}
        lines = overlay_lines(state)
        self.assertIn("p1", lines[0])
        self.assertIn("live", lines[0])
        self.assertIn("open", lines[1])
        state["party"]["microphone_muted"] = True
        self.assertIn("muted", overlay_lines(state)[1])

    def test_no_speech_claim_while_mic_disabled(self):
        state = {"signed_in": True, "party": {"party_id": "p1", "stage": "live"}}
        # microphone_enabled absent: the header must not claim mic state.
        self.assertEqual(len(overlay_lines(state)), 1)


class MemberLabelTests(unittest.TestCase):
    def test_you_and_state_markers(self):
        self.assertEqual(member_label({"online_id": "me", "you": True}),
                         ("me (you)", ""))
        self.assertEqual(member_label({"online_id": "a", "talking": True}),
                         ("a", "talking"))
        self.assertEqual(member_label({"online_id": "a", "muted": True}),
                         ("a", "muted"))
        # talking wins over muted
        self.assertEqual(member_label({"online_id": "a", "talking": True,
                                       "muted": True}), ("a", "talking"))

    def test_unknown_name(self):
        self.assertEqual(member_label({}), ("(unknown)", ""))

    def test_initials_stable_and_colored(self):
        text, color = initials({"online_id": "alice", "account_id": "7"})
        self.assertEqual(text, "A")
        self.assertTrue(color.startswith("#"))
        # Same account -> same chip; missing id falls back to the name bytes.
        self.assertEqual(initials({"online_id": "alice", "account_id": "7"}),
                         (text, color))
        self.assertEqual(initials({})[0], "?")


class DecodeAvatarTests(unittest.TestCase):
    def test_no_bytes_or_garbage_degrade_to_none(self):
        # None/empty never reach Pillow; corrupt data fails its loader.
        self.assertIsNone(decode_avatar(None, None))
        self.assertIsNone(decode_avatar(b"", None))
        self.assertIsNone(decode_avatar(b"not an image", None))


class CornerTests(unittest.TestCase):
    def test_corners_and_small_work_area(self):
        area = (0, 0, 1920, 1040)
        self.assertEqual(corner_position(area, (300, 100), "top-right"), (1604, 16))
        self.assertEqual(corner_position(area, (300, 100), "bottom-left"), (16, 924))
        self.assertEqual(corner_position((10, 20, 100, 100), (500, 500), "bottom-right"), (10, 20))


class OverlayLifecycleTests(unittest.TestCase):
    def test_provider_signature(self):
        calls = []

        def provider():
            calls.append(1)
            return {"signed_in": False}, []

        overlay = DesktopOverlay(None, provider)
        self.assertFalse(overlay.visible)
        # refresh() is a no-op without a window: the provider is not read.
        overlay.refresh()
        self.assertEqual(calls, [])

    def test_hide_idempotent(self):
        overlay = DesktopOverlay(None, lambda: (None, []))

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


if __name__ == "__main__":
    unittest.main()