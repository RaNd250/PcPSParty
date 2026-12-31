import os
import unittest
from unittest.mock import patch

from pcpsparty.feature_gates import LiveCapability, LiveIntegrationUnavailable, live_capabilities, require_live
from pcpsparty.psn import PsnLogin
from test_psn_login import REDIRECT, FakeTransport, account_body, json_reply, token_body


class LiveGateTests(unittest.TestCase):
    def assert_closed(self):
        self.assertEqual(live_capabilities(), frozenset())
        for capability in LiveCapability:
            with self.assertRaises(LiveIntegrationUnavailable):
                require_live(capability)

    def test_feature_gate_cannot_be_enabled_by_environment_or_psn_sign_in(self):
        self.assert_closed()
        with patch.dict(os.environ, {"SQUADDOCK_LIVE": "true", "SQUADDOCK_PEER_VOICE": "1"}):
            self.assert_closed()
            # Completing the chiaki-ng-parity research sign-in (fully offline,
            # synthetic fixtures) must not unlock any live capability.
            transport = FakeTransport(json_reply(token_body()), json_reply(account_body()))
            session = PsnLogin(transport, clock=lambda: 1000.0)
            self.assertTrue(session.complete_login(REDIRECT))
            self.assert_closed()
        with self.assertRaises(LiveIntegrationUnavailable):
            require_live("peer voice")
