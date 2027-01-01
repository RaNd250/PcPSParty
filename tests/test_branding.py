"""Verify the display identity without opening devices or making network calls."""
from pathlib import Path
import unittest

from pcpsparty import APP_NAME
from pcpsparty.tray import WindowsTray


class BrandingTests(unittest.TestCase):
    def test_brand_and_icon_files(self):
        self.assertEqual(APP_NAME, "SquadDock")
        icons = Path(__file__).resolve().parent.parent / "assets" / "icons"
        self.assertIn("<title>SquadDock icon</title>", (icons / "squaddock.svg").read_text())
        self.assertTrue((icons / "squaddock.ico").is_file())
        self.assertTrue((icons / "squaddock-512.png").is_file())

    def test_tray_data_uses_new_brand(self):
        tray = WindowsTray.__new__(WindowsTray)
        tray.hwnd = 1
        tray.icon = 2
        self.assertEqual(tray._data().tip, APP_NAME)


if __name__ == "__main__":
    unittest.main()