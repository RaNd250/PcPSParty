"""Headless lifecycle test for the automatic friends load after sign-in.

While idle, _poll_party re-reads the bridge status every 300 ms and
_auto_friends_after_signin turns a signed-in status into exactly one
friends fetch per session — both sign-in paths (NPSSO and code approval)
end that way, so the single transition check covers both. No real window
or bridge is needed; the manual "Load friends" path is untouched.
"""
import unittest
from unittest.mock import Mock
try:
    from pcpsparty.gui import PartyWindow
except ModuleNotFoundError as e:
    if e.name not in ("tkinter", "_tkinter"):
        raise
    PartyWindow = None


@unittest.skipIf(PartyWindow is None, "Tkinter unavailable")
class AutoFriendsAfterSignInTests(unittest.TestCase):
    def window(self):
        app = PartyWindow.__new__(PartyWindow)
        app.party_bridge = Mock()
        app.party_busy = False
        app.exiting = False
        app.party_last_status = None
        app._auto_friends_started = False
        app.party_refresh_friends_clicked = Mock()
        return app

    def test_signed_out_never_loads(self):
        app = self.window()
        app._auto_friends_after_signin()
        app.party_refresh_friends_clicked.assert_not_called()

    def test_loads_exactly_once_per_signin_session(self):
        app = self.window()
        app.party_last_status = {"signed_in": True}
        app._auto_friends_after_signin()
        app._auto_friends_after_signin()  # same session: no repeat
        app.party_refresh_friends_clicked.assert_called_once()

    def test_signout_resets_for_the_next_session(self):
        app = self.window()
        app.party_last_status = {"signed_in": True}
        app._auto_friends_after_signin()
        app.party_last_status = {"signed_in": False}
        app._auto_friends_after_signin()
        app.party_last_status = {"signed_in": True}
        app._auto_friends_after_signin()
        self.assertEqual(app.party_refresh_friends_clicked.call_count, 2)

    def test_busy_or_bridgeless_defers_without_consuming(self):
        app = self.window()
        app.party_last_status = {"signed_in": True}
        app.party_busy = True
        app._auto_friends_after_signin()
        app.party_busy = False
        app.party_bridge = None
        app._auto_friends_after_signin()
        app.party_refresh_friends_clicked.assert_not_called()
        # Still pending once the bridge is back and idle.
        app.party_bridge = Mock()
        app._auto_friends_after_signin()
        app.party_refresh_friends_clicked.assert_called_once()

    def test_status_without_signed_in_key_never_loads(self):
        app = self.window()
        app.party_last_status = {}
        app._auto_friends_after_signin()
        app.party_refresh_friends_clicked.assert_not_called()
        self.assertFalse(app._auto_friends_started)


if __name__ == "__main__":
    unittest.main()