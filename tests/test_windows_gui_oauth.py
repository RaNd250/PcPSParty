"""Windows-only actual Tk widget lifecycle, no external browser or hardware.

The default-browser opener is intercepted explicitly; local synthetic provider
HTTP requests exercise the callback and real Tk timer. Interactive browser clicks,
system tray behavior on a logged-in user's desktop, PSN and audio are not tested.
A Windows runner lacking Tk or a desktop context fails rather than silently skips.
"""
import sys
import time
import unittest
from unittest.mock import patch

from pcpsparty.auth import DISCONNECTED
from pcpsparty.oauth_demo import COMPLETE, CANCELLED
from test_browser_oauth_demo import approve, redirect


@unittest.skipUnless(sys.platform == "win32", "Actual Windows Tk lifecycle only")
class WindowsBrowserOAuthGuiTests(unittest.TestCase):
    def setUp(self):
        import tkinter as tk
        from pcpsparty.gui import PartyWindow

        self.root = tk.Tk()
        try:
            self.root.withdraw()
            self.app = PartyWindow(self.root)
            self.root.update_idletasks()
            self.root.update()  # Drain the initial ttk theme event before cancellation.
        except BaseException:
            self.root.destroy()
            raise
        self.addCleanup(self.app.exit_app)

    def start(self):
        opened = []
        self.app.start_browser_demo(lambda url, **kw: opened.append((url, kw)) or True)
        flow = self.app.browser_demo
        self.assertIsNotNone(flow)
        self.assertEqual(opened, [(flow.browser_url, {"new": 2})])
        self.assertEqual(str(self.app.demo_copy["state"]), "normal")
        self.assertEqual(str(self.app.demo_paste["state"]), "normal")
        self.assertEqual(str(self.app.demo_cancel["state"]), "normal")
        self.assertEqual(self.app.account_status.get(), DISCONNECTED)
        return flow

    def wait_for_finish(self, expected, flow):
        deadline = time.monotonic() + 5
        while self.app.browser_demo is not None and time.monotonic() < deadline:
            self.root.update()
            time.sleep(.025)
        self.assertIsNone(self.app.browser_demo, "Tk callback poll did not finish")
        self.assertEqual(self.app.demo_status.get(), expected)
        self.assertEqual(self.app.account_status.get(), DISCONNECTED)
        self.assertEqual(str(self.app.demo_copy["state"]), "disabled")
        self.assertEqual(str(self.app.demo_paste["state"]), "disabled")
        self.assertEqual(str(self.app.demo_cancel["state"]), "disabled")
        self.assertIsNone(self.app.demo_timer)
        self.assertFalse(flow.thread.is_alive())

    def test_automatic_callback_updates_actual_tk_without_paste(self):
        with patch("pcpsparty.gui.simpledialog.askstring") as paste:
            flow = self.start()
            self.assertEqual(redirect(flow, approve(flow))[0], 200)
            self.wait_for_finish(COMPLETE, flow)
            paste.assert_not_called()

    def test_cancel_stops_listener_and_actual_tk_timer(self):
        flow = self.start()
        self.app.cancel_browser_demo()
        self.wait_for_finish(CANCELLED, flow)
        self.assertFalse(flow.pending)

    def test_exact_manual_fallback_updates_actual_tk(self):
        flow = self.start()
        callback = approve(flow)
        with patch("pcpsparty.gui.simpledialog.askstring", return_value=callback) as paste:
            self.app.paste_demo_callback()
            paste.assert_called_once()
            self.wait_for_finish(COMPLETE, flow)
            self.assertEqual(self.app.demo_session.state, "confirm")
            self.app.demo_confirm.invoke()
            self.assertEqual(self.app.demo_session.state, "signed-in")
            self.assertEqual(self.app.account_status.get(), DISCONNECTED)
            self.app.demo_signout.invoke()
            self.assertEqual(self.app.demo_session.state, "signed-out")
            self.assertIsNone(self.app.demo_session_timer)


if __name__ == "__main__":
    unittest.main()
