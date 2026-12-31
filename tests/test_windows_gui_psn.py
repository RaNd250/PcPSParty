"""Windows-only actual Tk widget lifecycle for the chiaki-ng-parity PSN
research sign-in, no external browser or Sony endpoint.

The default-browser opener is intercepted explicitly and the session uses
the offline FakeTransport from test_psn_login (synthetic fixtures only).
Interactive Sony sign-in pages, system tray behavior on a logged-in user's
desktop, party voice and audio are not tested. A Windows runner lacking Tk
or a desktop context fails rather than silently skips.
"""
import sys
import time
import unittest
import urllib.parse
from unittest.mock import patch

from pcpsparty import psn
from pcpsparty.psn import PsnLogin
from test_psn_login import (
    FAKE_TOKEN, REDIRECT, FakeTransport, account_body, json_reply, token_body,
)


@unittest.skipUnless(sys.platform == "win32", "Actual Windows Tk lifecycle only")
class WindowsPsnLoginGuiTests(unittest.TestCase):
    def setUp(self):
        import tkinter as tk
        from pcpsparty.gui import PartyWindow

        self.transport = FakeTransport(json_reply(token_body()),
                                       json_reply(account_body()))
        self.session = PsnLogin(self.transport, clock=time.time)
        self.root = tk.Tk()
        try:
            self.root.withdraw()
            self.app = PartyWindow(self.root, psn=self.session)
            self.root.update_idletasks()
            self.root.update()  # Drain the initial ttk theme event.
        except BaseException:
            self.root.destroy()
            raise
        self.addCleanup(self.app.exit_app)

    def test_signin_opens_chiaki_ng_authorize_url(self):
        opened = []
        with patch("pcpsparty.gui.messagebox.askyesno", return_value=True):
            self.app.psn_signin(lambda url, **kw: opened.append((url, kw)) or True)
        self.assertEqual(len(opened), 1)
        url, kwargs = opened[0]
        parsed = urllib.parse.urlsplit(url)
        self.assertEqual((parsed.scheme, parsed.hostname, parsed.path),
                         ("https", psn.AUTHORITY_HOST, "/2.0/oauth/authorize"))
        query = dict(urllib.parse.parse_qsl(parsed.query))
        self.assertEqual(query["client_id"], psn.CLIENT_ID)
        self.assertEqual(query["redirect_uri"], psn.REDIRECT_PAGE)
        self.assertEqual(query["scope"], " ".join(psn.SCOPES))
        self.assertTrue(query["duid"].startswith(psn.DUID_PREFIX))
        self.assertEqual(kwargs, {"new": 2})
        self.assertEqual(str(self.app.psn_paste_button["state"]), "normal")
        self.assertIn("Sign in with PlayStation", self.app.psn_status.get())
        self.assertEqual(self.transport.requests, [])  # no token call yet

    def test_declined_confirmation_opens_no_browser(self):
        with patch("pcpsparty.gui.messagebox.askyesno", return_value=False):
            self.app.psn_signin(lambda url, **kw: self.fail("browser must not open"))
        self.assertEqual(str(self.app.psn_paste_button["state"]), "disabled")
        self.assertEqual(self.transport.requests, [])

    def complete_research_login(self):
        with patch("pcpsparty.gui.messagebox.askyesno", return_value=True), \
                patch("pcpsparty.gui.simpledialog.askstring", return_value=REDIRECT):
            self.app.psn_signin(lambda url, **kw: True)
            self.app.paste_psn_redirect()
        # The exchange runs on a worker thread and reports back through
        # root.after(0, ...); drain the real Tk loop until it lands.
        deadline = time.monotonic() + 5
        while (str(self.app.psn_signin_button["state"]) != "normal"
               and time.monotonic() < deadline):
            self.root.update()
            time.sleep(.025)
        self.assertEqual(str(self.app.psn_signin_button["state"]), "normal",
                         "Tk callback poll did not finish")

    def test_paste_exchanges_code_and_shows_account_id(self):
        self.complete_research_login()
        self.assertIn("FYHpffQQIhE=", self.app.psn_status.get())
        self.assertEqual(str(self.app.psn_signout_button["state"]), "normal")
        self.assertTrue(self.session.signed_in)
        # chiaki-ng request shapes reached the offline transport.
        self.assertEqual([r.method for r in self.transport.requests],
                         ["POST", "GET"])
        self.assertEqual(self.transport.token_request.url, psn.TOKEN_URL)
        self.assertEqual(self.transport.account_request.url,
                         f"{psn.TOKEN_URL}/{FAKE_TOKEN}")

    def test_failed_exchange_reports_sanitized_error(self):
        self.transport.replies = [
            json_reply(b'{"error": "invalid_grant", "error_description": "SECRET"}')]
        with patch("pcpsparty.gui.messagebox.askyesno", return_value=True), \
                patch("pcpsparty.gui.simpledialog.askstring", return_value=REDIRECT):
            self.app.psn_signin(lambda url, **kw: True)
            self.app.paste_psn_redirect()
        deadline = time.monotonic() + 5
        while (str(self.app.psn_signin_button["state"]) != "normal"
               and time.monotonic() < deadline):
            self.root.update()
            time.sleep(.025)
        self.assertIn("invalid_grant", self.app.psn_status.get())
        self.assertNotIn("SECRET", self.app.psn_status.get())
        self.assertEqual(str(self.app.psn_paste_button["state"]), "normal")
        self.assertFalse(self.session.signed_in)

    def test_signout_clears_token_material(self):
        self.complete_research_login()
        self.app.psn_signout()
        self.assertFalse(self.session.signed_in)
        self.assertIsNone(self.session.account_id)
        self.assertEqual(str(self.app.psn_signout_button["state"]), "disabled")
        self.assertEqual(str(self.app.psn_paste_button["state"]), "disabled")
        self.assertEqual(str(self.app.psn_signin_button["state"]), "normal")
        self.assertIn("Signed out", self.app.psn_status.get())


if __name__ == "__main__":
    unittest.main()