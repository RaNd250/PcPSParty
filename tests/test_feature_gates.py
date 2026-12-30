import os
import unittest
from unittest.mock import patch

from pcpsparty.feature_gates import LiveCapability, LiveIntegrationUnavailable, live_capabilities, require_live
from pcpsparty.oauth_demo import LocalBrowserOAuthDemo
from test_browser_oauth_demo import approve, redirect


class LiveGateTests(unittest.TestCase):
    def assert_closed(self):
        self.assertEqual(live_capabilities(), frozenset())
        for capability in LiveCapability:
            with self.assertRaises(LiveIntegrationUnavailable):
                require_live(capability)

    def test_feature_gate_cannot_be_enabled_by_environment_or_mock_auth(self):
        self.assert_closed()
        with patch.dict(os.environ, {"SQUADDOCK_LIVE": "true", "SQUADDOCK_PEER_VOICE": "1"}):
            self.assert_closed()
            with LocalBrowserOAuthDemo(approved_mock=True) as demo:
                self.assertEqual(redirect(demo, approve(demo))[0], 200)
                self.assert_closed()
        with self.assertRaises(LiveIntegrationUnavailable):
            require_live("peer voice")
