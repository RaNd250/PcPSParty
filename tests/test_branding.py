"""Verify the display identity without opening devices or making network calls."""
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from pcpsparty import APP_NAME
from pcpsparty.auth import DISCONNECTED
from pcpsparty.controller import SDLDualSense
from pcpsparty.tray import WindowsTray


class BrandingTests(unittest.TestCase):
    def test_brand_and_icon_files(self):
        self.assertEqual(APP_NAME, "SquadDock")
        self.assertIn(APP_NAME, DISCONNECTED)
        icons = Path(__file__).resolve().parent.parent / "assets" / "icons"
        self.assertIn("<title>SquadDock icon</title>", (icons / "squaddock.svg").read_text())
        self.assertTrue((icons / "squaddock.ico").is_file())
        self.assertTrue((icons / "squaddock-512.png").is_file())

    def test_tray_data_uses_new_brand(self):
        tray = WindowsTray.__new__(WindowsTray)
        tray.hwnd = 1
        tray.icon = 2
        self.assertEqual(tray._data().tip, APP_NAME)

    def test_new_and_legacy_sdl2_variable(self):
        with tempfile.TemporaryDirectory() as temp:
            modern = Path(temp) / "modern.dll"
            legacy = Path(temp) / "legacy.dll"
            modern.touch()
            legacy.touch()
            for settings, expected in (
                ({"PCPSPARTY_SDL2": str(legacy)}, legacy),
                ({"PCPSPARTY_SDL2": str(legacy), "SQUADDOCK_SDL2": str(modern)}, modern),
            ):
                with self.subTest(settings=list(settings)), patch.dict(os.environ, settings, clear=True):
                    with patch("pcpsparty.controller.ctypes.CDLL", side_effect=OSError("test")) as load:
                        with self.assertRaises(RuntimeError):
                            SDLDualSense()
                        load.assert_called_once_with(str(expected))


if __name__ == "__main__":
    unittest.main()
