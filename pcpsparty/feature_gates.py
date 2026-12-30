"""Explicit extension boundary for future approved external integrations.

There is no peer provider, live authentication, socket transport, or live
voice capture. The separate local level-only diagnostic cannot enable any of
these capabilities. No setting, CLI switch, or synthetic callback can enable these
capabilities. A separately reviewed provider implementation must replace this
closed gate before any live feature is exposed.
"""
from enum import Enum


class LiveCapability(Enum):
    ACCOUNT_IDENTITY = "account identity"
    PARTY_MEMBERSHIP = "party membership"
    PEER_VOICE = "peer voice"
    AUDIO_CAPTURE = "audio capture"


class LiveIntegrationUnavailable(RuntimeError):
    """The prototype deliberately has no approved external provider."""


def require_live(capability: LiveCapability):
    if not isinstance(capability, LiveCapability):
        raise LiveIntegrationUnavailable("Unknown live capability")
    raise LiveIntegrationUnavailable("Live integrations are unavailable in the offline prototype")


def live_capabilities() -> frozenset[LiveCapability]:
    """Synthetic OAuth cannot alter this immutable empty result."""
    return frozenset()
