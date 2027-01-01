"""SquadDock Xbox prototype: pure UI state model (reference implementation).

Offline and side-effect free: standard library only, no I/O, no network, no audio.
`reduce()` takes a state and an action and returns a state; it never performs or
requests a live action. Every "live" activation (joining a party, messaging a
friend, using the microphone) only produces an *unavailable* notice code.

The C# port in xbox/src/SquadDock.Core (Reducer.cs) must behave identically. Both
are checked against the shared vectors in xbox/core/vectors.json.
"""

SCREENS = ("party", "friends", "voice", "settings")

# Fixed item counts for screens that do not depend on fixture data.
VOICE_ITEM_COUNT = 2     # 0: join voice (unavailable), 1: mute microphone (unavailable)
SETTINGS_ITEM_COUNT = 3  # 0: text size, 1: high contrast, 2: reduce motion

TEXT_SCALES = (100, 125, 150)

NOTICE_LIVE_PARTY_UNAVAILABLE = "LIVE_PARTY_UNAVAILABLE"
NOTICE_LIVE_FRIENDS_UNAVAILABLE = "LIVE_FRIENDS_UNAVAILABLE"
NOTICE_VOICE_CAPTURE_NOT_IMPLEMENTED = "VOICE_CAPTURE_NOT_IMPLEMENTED"

NOTICES = (
    NOTICE_LIVE_PARTY_UNAVAILABLE,
    NOTICE_LIVE_FRIENDS_UNAVAILABLE,
    NOTICE_VOICE_CAPTURE_NOT_IMPLEMENTED,
)

SETTING_TEXT_SCALE = 0
SETTING_HIGH_CONTRAST = 1
SETTING_REDUCE_MOTION = 2


def initial_state(party_count, friend_count):
    """Start state: Party screen, focus on the first item everywhere, no notice."""
    return {
        "screen": "party",
        "focus": {name: 0 for name in SCREENS},
        "notice": None,
        "textScale": TEXT_SCALES[0],
        "highContrast": False,
        "reduceMotion": False,
        "counts": {
            "party": max(0, int(party_count)),
            "friends": max(0, int(friend_count)),
            "voice": VOICE_ITEM_COUNT,
            "settings": SETTINGS_ITEM_COUNT,
        },
    }


def item_count(state, screen=None):
    return state["counts"][screen if screen is not None else state["screen"]]


def _copy(state):
    clone = dict(state)
    clone["focus"] = dict(state["focus"])
    clone["counts"] = dict(state["counts"])
    return clone


def _step(action):
    """Direction of a delta-carrying action: 1, -1, or 0 when invalid (ignored)."""
    delta = action.get("delta")
    if isinstance(delta, bool) or not isinstance(delta, int) or delta == 0:
        return 0
    return 1 if delta > 0 else -1


def reduce(state, action):  # noqa: A001 - mirrors the C# Reducer.Reduce name
    """Return the next state. Invalid or unknown actions return `state` unchanged.

    Rules (identical in the C# port):
    - navigate: jump to a named screen; unknown names are ignored. Clears notice.
    - cycleScreen: move to the next/previous screen, wrapping around. Clears notice.
    - moveFocus: move within the current screen's items, clamped (no wrap). Clears notice.
      Focus is remembered per screen.
    - activate: Party/Friends/Voice items only set an "unavailable" notice (and are a
      no-op when the list is empty). Settings items change a local preference.
    - dismiss: clears the notice.
    """
    if not isinstance(action, dict):
        return state
    kind = action.get("type")

    if kind == "navigate":
        target = action.get("screen")
        if target not in SCREENS:
            return state
        nxt = _copy(state)
        nxt["screen"] = target
        nxt["notice"] = None
        return nxt

    if kind == "cycleScreen":
        step = _step(action)
        if step == 0:
            return state
        nxt = _copy(state)
        nxt["screen"] = SCREENS[(SCREENS.index(state["screen"]) + step) % len(SCREENS)]
        nxt["notice"] = None
        return nxt

    if kind == "moveFocus":
        step = _step(action)
        if step == 0:
            return state
        count = item_count(state)
        nxt = _copy(state)
        if count == 0:
            nxt["focus"][state["screen"]] = 0
        else:
            nxt["focus"][state["screen"]] = min(
                count - 1, max(0, state["focus"][state["screen"]] + step)
            )
        nxt["notice"] = None
        return nxt

    if kind == "activate":
        screen = state["screen"]
        if item_count(state) == 0:
            return state
        nxt = _copy(state)
        if screen == "party":
            nxt["notice"] = NOTICE_LIVE_PARTY_UNAVAILABLE
        elif screen == "friends":
            nxt["notice"] = NOTICE_LIVE_FRIENDS_UNAVAILABLE
        elif screen == "voice":
            nxt["notice"] = NOTICE_VOICE_CAPTURE_NOT_IMPLEMENTED
        else:  # settings
            nxt["notice"] = None
            index = state["focus"]["settings"]
            if index == SETTING_TEXT_SCALE:
                at = TEXT_SCALES.index(state["textScale"])
                nxt["textScale"] = TEXT_SCALES[(at + 1) % len(TEXT_SCALES)]
            elif index == SETTING_HIGH_CONTRAST:
                nxt["highContrast"] = not state["highContrast"]
            elif index == SETTING_REDUCE_MOTION:
                nxt["reduceMotion"] = not state["reduceMotion"]
        return nxt

    if kind == "dismiss":
        if state["notice"] is None:
            return state
        nxt = _copy(state)
        nxt["notice"] = None
        return nxt

    return state


def project(state):
    """Flat, language-neutral view compared by the shared conformance vectors."""
    return {
        "screen": state["screen"],
        "focusIndex": state["focus"][state["screen"]],
        "itemCount": item_count(state),
        "notice": state["notice"],
        "textScale": state["textScale"],
        "highContrast": state["highContrast"],
        "reduceMotion": state["reduceMotion"],
    }
