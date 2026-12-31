import unittest
from unittest.mock import Mock, patch
from pcpsparty.demo_session import DemoSession
try:
    from pcpsparty.gui import PartyWindow
except ModuleNotFoundError as e:
    if e.name not in ("tkinter", "_tkinter"):
        raise
    PartyWindow = None


@unittest.skipIf(PartyWindow is None, "Tkinter unavailable")
class TrayLifecycleTests(unittest.TestCase):
    def window(self):
        app = PartyWindow.__new__(PartyWindow)
        app.root = Mock()
        app.icon_path = "icon.ico"
        app.tray = None
        app.browser_demo = None
        app.demo_timer = None
        app.demo_session = DemoSession()
        app.demo_session_timer = None
        app.demo_session_status = Mock()
        app.demo_confirm = Mock()
        app.demo_signout = Mock()
        app.demo_copy = Mock()
        app.demo_paste = Mock()
        app.demo_cancel = Mock()
        app.exiting = False
        app.mic_diagnostic = None
        app.party_timer = None
        app.party_capture = None
        app.party_speaker = None
        app.party_bridge = None
        app.party_busy = False
        app.on_focus_lost = Mock()
        app.party = Mock()
        app.overlay = Mock(visible=False, click_through=True)
        app.disable_controller = Mock()
        app.toggle_overlay = Mock()
        return app

    @patch("pcpsparty.gui.sys.platform", "win32")
    @patch("pcpsparty.gui.WindowsTray")
    def test_x_preserves_party_and_reuses_icon(self, tray_cls):
        app = self.window()
        tray_cls.return_value.show.return_value = True
        app.close()
        app.close()
        tray_cls.assert_called_once()
        app.root.withdraw.assert_called()
        app.root.destroy.assert_not_called()
        app.disable_controller.assert_not_called()
        app.overlay.hide.assert_not_called()
        app.on_focus_lost.assert_called()
        app.restore_window()
        app.root.deiconify.assert_called_once()
        app.root.lift.assert_called_once()
        app.demo_session.authorize()
        app.demo_session.confirm()
        app.exit_app()
        app.exit_app()
        self.assertEqual(app.demo_session.state, "signed-out")
        self.assertIsNone(app.demo_session_timer)
        tray_cls.return_value.close.assert_called_once()
        app.root.destroy.assert_called_once()
        app.disable_controller.assert_called_once()

    @patch("pcpsparty.gui.sys.platform", "win32")
    @patch("pcpsparty.gui.WindowsTray", side_effect=OSError("no Explorer"))
    def test_failed_registration_falls_back_to_taskbar(self, _):
        app = self.window()
        app.close()
        app.root.iconify.assert_called_once()
        app.root.withdraw.assert_not_called()
        app.root.destroy.assert_not_called()

    @patch("pcpsparty.gui.sys.platform", "win32")
    @patch("pcpsparty.gui.WindowsTray")
    def test_non_clickthrough_overlay_hidden(self, tray_cls):
        app = self.window()
        app.overlay.visible = True
        app.overlay.click_through = False
        tray_cls.return_value.show.return_value = True
        app.close()
        app.toggle_overlay.assert_called_once()
        app.root.withdraw.assert_called_once()

    @patch("pcpsparty.gui.sys.platform", "linux")
    def test_non_windows_close_exits(self):
        app = self.window()
        app.close()
        app.root.destroy.assert_called_once()
