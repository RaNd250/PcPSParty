"""Headless lifecycle test for the periodic friends/invites refresh.

While idle, _poll_party re-reads the bridge status every 300 ms;
_auto_friends_after_signin arms both refresh deadlines on the signed-in
transition and _periodic_refresh keeps the lists fresh (friends every
30 s, invites every 10 s) for as long as the session stays signed in.
No real window or bridge is needed; the manual buttons are untouched.
"""
import unittest
from unittest.mock import Mock, patch
try:
    from pcpsparty.gui import PartyWindow
except ModuleNotFoundError as e:
    if e.name not in ("tkinter", "_tkinter"):
        raise
    PartyWindow = None


@unittest.skipIf(PartyWindow is None, "Tkinter unavailable")
class PeriodicRefreshTests(unittest.TestCase):
    def window(self):
        app = PartyWindow.__new__(PartyWindow)
        app.party_bridge = Mock()
        app.party_busy = False
        app.exiting = False
        app.party_last_status = None
        app._auto_friends_started = False
        app._friends_due = 0.0
        app._invites_due = 0.0
        app.party_refresh_friends_clicked = Mock()
        app.party_refresh_invites_clicked = Mock()
        return app

    def test_signed_out_never_refreshes(self):
        app = self.window()
        app._auto_friends_after_signin()
        app._periodic_refresh()
        app.party_refresh_friends_clicked.assert_not_called()
        app.party_refresh_invites_clicked.assert_not_called()

    def test_signin_arms_both_refreshes_immediately(self):
        app = self.window()
        app.party_last_status = {"signed_in": True}
        with patch("time.monotonic", return_value=1000.0):
            app._auto_friends_after_signin()
            app._periodic_refresh()
        app.party_refresh_friends_clicked.assert_called_once()
        app.party_refresh_invites_clicked.assert_called_once()

    def test_friends_30s_invites_10s_periods(self):
        app = self.window()
        app.party_last_status = {"signed_in": True}
        with patch("time.monotonic") as clock:
            clock.return_value = 1000.0
            app._auto_friends_after_signin()
            app._periodic_refresh()  # both fire (deadlines were 1000)
            clock.return_value = 1009.5
            app._periodic_refresh()  # neither due yet
            app.party_refresh_friends_clicked.assert_called_once()
            app.party_refresh_invites_clicked.assert_called_once()
            clock.return_value = 1010.0
            app._periodic_refresh()  # invites due again (10 s period)
            app.party_refresh_friends_clicked.assert_called_once()
            app.party_refresh_invites_clicked.assert_called()
            clock.return_value = 1030.0
            app._periodic_refresh()  # friends due again (30 s period)
            app.party_refresh_friends_clicked.assert_called()
        self.assertGreaterEqual(app.party_refresh_invites_clicked.call_count, 2)
        self.assertGreaterEqual(app.party_refresh_friends_clicked.call_count, 2)

    def test_busy_defers_without_skipping_a_period(self):
        app = self.window()
        app.party_last_status = {"signed_in": True}
        with patch("time.monotonic", return_value=1000.0):
            app._auto_friends_after_signin()
            app.party_busy = True
            app._periodic_refresh()
            app.party_refresh_friends_clicked.assert_not_called()
            app.party_busy = False
            app._periodic_refresh()  # deadline never advanced: fires now
        app.party_refresh_friends_clicked.assert_called_once()
        app.party_refresh_invites_clicked.assert_called_once()

    def test_signout_disarms_and_resignin_rearms(self):
        app = self.window()
        app.party_last_status = {"signed_in": True}
        app._auto_friends_after_signin()
        app.party_last_status = {"signed_in": False}
        app._auto_friends_after_signin()
        self.assertFalse(app._auto_friends_started)
        app._periodic_refresh()
        app.party_refresh_friends_clicked.assert_not_called()
        app.party_last_status = {"signed_in": True}
        with patch("time.monotonic", return_value=2000.0):
            app._auto_friends_after_signin()
            app._periodic_refresh()
        app.party_refresh_friends_clicked.assert_called_once()

    def test_busy_or_bridgeless_defers_without_consuming(self):
        app = self.window()
        app.party_last_status = {"signed_in": True}
        app.party_busy = True
        app._auto_friends_after_signin()
        self.assertFalse(app._auto_friends_started)
        app.party_busy = False
        app.party_bridge = None
        app._auto_friends_after_signin()
        self.assertFalse(app._auto_friends_started)
        # Still pending once the bridge is back and idle.
        app.party_bridge = Mock()
        app._auto_friends_after_signin()
        self.assertTrue(app._auto_friends_started)

    def test_status_without_signed_in_key_never_arms(self):
        app = self.window()
        app.party_last_status = {}
        app._auto_friends_after_signin()
        self.assertFalse(app._auto_friends_started)


if __name__ == "__main__":
    unittest.main()