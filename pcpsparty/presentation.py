"""Pure layout and avatar helpers for the desktop client."""
from __future__ import annotations

import re
import zlib
from dataclasses import dataclass



# White text on every one of these has a contrast ratio >= 4.5 (WCAG AA).
AVATAR_COLORS = (
    "#5b5fc7", "#0f7b6c", "#b4412c", "#8a4fbf",
    "#1f6fb2", "#a1630a", "#b0366b", "#3f6f2a",
)

_PARENS = re.compile(r"\([^)]*\)|\[[^\]]*\]")


def initials(name: str) -> str:
    """Up to two letters for an avatar fallback; "?" if nothing usable."""
    cleaned = _PARENS.sub(" ", name or "")
    words = [w for w in (_strip_symbols(p) for p in cleaned.split()) if w]
    if not words:
        return "?"
    return "".join(w[0] for w in words[:2]).upper()


def _strip_symbols(word: str) -> str:
    start = 0
    while start < len(word) and not word[start].isalnum():
        start += 1
    return word[start:]


def avatar_color(name: str) -> str:
    """Stable (process-independent) colour for a name."""
    return AVATAR_COLORS[zlib.crc32((name or "").encode("utf-8")) % len(AVATAR_COLORS)]


# --- Responsive layout ------------------------------------------------------

@dataclass(frozen=True)
class LayoutSpec:
    mode: str           # "wide" | "medium" | "compact"
    side_width: int     # participant column, px (0 when inline)
    show_side: bool
    avatar_size: int = 36   # display density: avatar diameter, px
    card_pad: int = 3       # display density: vertical padding per list row, px


def layout_for_width(width: int) -> LayoutSpec:
    if width >= 1100:
        return LayoutSpec("wide", 280, True, 36, 3)
    if width >= 820:
        return LayoutSpec("medium", 230, True, 32, 2)
    return LayoutSpec("compact", 0, False, 28, 1)
