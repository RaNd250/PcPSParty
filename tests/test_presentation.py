"""Offline tests for the pure presentation logic. No Tk, audio or network."""
import unittest

from pcpsparty import presentation as p



def _luminance(hex_color):
    def chan(v):
        v /= 255
        return v / 12.92 if v <= 0.03928 else ((v + 0.055) / 1.055) ** 2.4
    r, g, b = (int(hex_color[i:i + 2], 16) for i in (1, 3, 5))
    return 0.2126 * chan(r) + 0.7152 * chan(g) + 0.0722 * chan(b)


class InitialsTests(unittest.TestCase):
    def test_two_words_and_annotations_ignored(self):
        self.assertEqual(p.initials("Alex (mock)"), "A")
        self.assertEqual(p.initials("You (local)"), "Y")
        self.assertEqual(p.initials("jo van dyke"), "JV")

    def test_fallbacks(self):
        self.assertEqual(p.initials(""), "?")
        self.assertEqual(p.initials("(mock)"), "?")
        self.assertEqual(p.initials("***"), "?")
        self.assertEqual(p.initials("_x"), "X")
        self.assertEqual(p.initials("Ωμέγα Άλφα"), "ΩΆ")

    def test_color_stable_and_accessible(self):
        self.assertEqual(p.avatar_color("Sam (mock)"), p.avatar_color("Sam (mock)"))
        self.assertIn(p.avatar_color("anything"), p.AVATAR_COLORS)
        white = _luminance("#ffffff")
        for color in p.AVATAR_COLORS:
            self.assertGreaterEqual((white + .05) / (_luminance(color) + .05), 4.5, color)


class LayoutTests(unittest.TestCase):
    def test_breakpoints(self):
        self.assertEqual(p.layout_for_width(1400).mode, "wide")
        self.assertEqual(p.layout_for_width(1100).mode, "wide")
        self.assertEqual(p.layout_for_width(1099).mode, "medium")
        self.assertEqual(p.layout_for_width(820).mode, "medium")
        compact = p.layout_for_width(630)
        self.assertEqual((compact.mode, compact.show_side, compact.side_width),
                         ("compact", False, 0))


class PaletteContrastTests(unittest.TestCase):
    def test_text_colours_meet_aa(self):
        try:
            from pcpsparty import ui_widgets as uw
        except ImportError:   # tkinter not installed
            self.skipTest("tkinter unavailable")

        def ratio(fg, bg):
            hi, lo = sorted((_luminance(fg), _luminance(bg)), reverse=True)
            return (hi + .05) / (lo + .05)

        pairs = [
            (uw.MUTED_TEXT, uw.SIDE_BG), (uw.MUTED_TEXT, uw.CONTENT_BG),
            (uw.LIVE_GREEN, uw.SIDE_BG), (uw.LIVE_GREEN, uw.CONTENT_BG),
            (uw.TEXT, uw.NOTICE_BG), (uw.TEXT, uw.CONTENT_BG),
            (uw.NAV_FG, uw.NAV_BG), (uw.NAV_MUTED, uw.NAV_BG),
            (uw.ACCENT, "#ffffff"), ("#ffffff", uw.ACCENT),
        ]
        for fg, bg in pairs:
            self.assertGreaterEqual(ratio(fg, bg), 4.5, (fg, bg))


if __name__ == "__main__":
    unittest.main()
