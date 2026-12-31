"""QA package cannot discover a research bridge or load account transport."""
import sys
import unittest
from unittest import mock
from pcpsparty import squadbridge
from pcpsparty.party_audio_smoke import run_party_audio_smoke

class FrozenQAGateTests(unittest.TestCase):
    def test_frozen_loader_refuses_even_explicit_path(self):
        with mock.patch.object(sys, "frozen", True, create=True), mock.patch.object(
                squadbridge, "_candidate_paths", side_effect=AssertionError("searched for research bridge")):
            self.assertIsNone(squadbridge.find_library("ignored.dll"))
            self.assertIsNone(squadbridge.find_library())
            bridge, reason = squadbridge.load("ignored.dll")
            self.assertIsNone(bridge)
            self.assertTrue(reason)
    def test_synthetic_audio_smoke(self):
        run_party_audio_smoke()
