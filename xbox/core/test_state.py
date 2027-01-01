"""Tests for the pure state model. Run: python3 -m unittest discover -s xbox/core -v"""
import copy
import json
import os
import unittest

import squaddock_state as S

HERE = os.path.dirname(os.path.abspath(__file__))


def _load(*parts):
    with open(os.path.join(HERE, *parts), encoding="utf-8") as handle:
        return json.load(handle)


FIXTURES = _load("..", "fixtures", "fixtures.json")
VECTORS = _load("vectors.json")["vectors"]


def run(actions, party=None, friends=None):
    state = S.initial_state(
        len(FIXTURES["party"]) if party is None else party,
        len(FIXTURES["friends"]) if friends is None else friends,
    )
    for action in actions:
        state = S.reduce(state, action)
    return state


class ConformanceVectors(unittest.TestCase):
    def test_vectors_present(self):
        self.assertGreaterEqual(len(VECTORS), 20)
        names = [v["name"] for v in VECTORS]
        self.assertEqual(len(names), len(set(names)), "vector names must be unique")

    def test_every_vector(self):
        for vector in VECTORS:
            counts = vector.get("counts", {})
            with self.subTest(vector["name"]):
                state = run(vector["actions"], counts.get("party"), counts.get("friends"))
                self.assertEqual(S.project(state), vector["expect"])


class Invariants(unittest.TestCase):
    def test_reduce_does_not_mutate_input(self):
        state = S.initial_state(4, 5)
        before = copy.deepcopy(state)
        for action in (
            {"type": "moveFocus", "delta": 1},
            {"type": "navigate", "screen": "settings"},
            {"type": "activate"},
            {"type": "cycleScreen", "delta": -1},
        ):
            S.reduce(state, action)
            self.assertEqual(state, before)

    def test_ignored_actions_return_same_object(self):
        state = S.initial_state(4, 5)
        for action in (
            {"type": "nope"},
            {"type": "navigate", "screen": "chat"},
            {"type": "moveFocus", "delta": 0},
            {"type": "moveFocus", "delta": True},
            {"type": "moveFocus", "delta": "1"},
            {"type": "dismiss"},
            None,
            "activate",
        ):
            self.assertIs(S.reduce(state, action), state, action)

    def test_no_live_effect_is_ever_produced(self):
        # Across a deterministic pseudo-random walk, live screens only ever yield
        # one of the three "unavailable" notices, focus stays in range and the
        # state shape never grows beyond the known keys.
        keys = set(S.initial_state(4, 5))
        seed = 12345
        state = S.initial_state(4, 5)
        kinds = ("navigate", "cycleScreen", "moveFocus", "activate", "dismiss")
        for _ in range(2000):
            seed = (seed * 1103515245 + 12345) % (2 ** 31)
            kind = kinds[seed % len(kinds)]
            seed = (seed * 1103515245 + 12345) % (2 ** 31)
            pick = seed % 8
            action = {"type": kind}
            if kind == "navigate":
                action["screen"] = S.SCREENS[pick % 4]
            else:
                action["delta"] = 1 if pick % 2 == 0 else -1
            state = S.reduce(state, action)
            self.assertEqual(set(state), keys)
            self.assertIn(state["screen"], S.SCREENS)
            self.assertTrue(state["notice"] is None or state["notice"] in S.NOTICES)
            for screen in S.SCREENS:
                self.assertGreaterEqual(state["focus"][screen], 0)
                self.assertLessEqual(state["focus"][screen], max(0, state["counts"][screen] - 1))
            self.assertIn(state["textScale"], S.TEXT_SCALES)
            if state["notice"] is not None:
                self.assertIn(state["screen"], ("party", "friends", "voice"))

    def test_settings_never_set_a_notice(self):
        state = run([{"type": "navigate", "screen": "settings"}])
        for _ in range(S.SETTINGS_ITEM_COUNT):
            state = S.reduce(state, {"type": "activate"})
            self.assertIsNone(state["notice"])
            state = S.reduce(state, {"type": "moveFocus", "delta": 1})


class Fixtures(unittest.TestCase):
    def test_fixture_data_is_clearly_fictional(self):
        self.assertTrue(FIXTURES["party"] and FIXTURES["friends"])
        for entry in FIXTURES["party"] + FIXTURES["friends"]:
            self.assertTrue(entry["name"].startswith("Sample "), entry)
        for entry in FIXTURES["party"]:
            self.assertTrue(entry["voice"].startswith("Sample "), entry)
        for entry in FIXTURES["friends"]:
            self.assertTrue(entry["presence"].startswith("Sample "), entry)

    def test_default_vector_counts_match_fixtures(self):
        # vectors.json hard-codes itemCount 4 (party) and 5 (friends) for defaults.
        self.assertEqual(len(FIXTURES["party"]), 4)
        self.assertEqual(len(FIXTURES["friends"]), 5)


if __name__ == "__main__":
    unittest.main()
