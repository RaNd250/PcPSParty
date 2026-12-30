"""Provider-neutral OAuth session groundwork, synthetic transports only.

No live HTTP transport, Sony identity, credentials or provider is configured.
An explicit reviewed provider approval and separately audited HTTPS transport
would be prerequisites to production integration.
"""

from dataclasses import dataclass, field
import json
import re
import time
from urllib.parse import urlencode, urlsplit

from .auth import CallbackAttempt, CallbackRejected


class OAuthRejected(ValueError):
    """Generic OAuth failure; never expose tokens or response bodies."""


def _endpoint(value, approved):
    if not isinstance(value, str) or value not in approved or len(value) > 1024:
        raise OAuthRejected("Endpoint is not explicitly approved")
    try:
        p = urlsplit(value)
        if (p.scheme != "https" or not p.hostname or p.username or p.password
                or p.port not in (None, 443) or not p.path.startswith("/")
                or p.query or p.fragment or any(not 33 <= ord(c) <= 126 for c in value)):
            raise ValueError()
        # Require a literal canonical authority, not encoded/ambiguous hostnames.
        if not re.fullmatch(r"[a-z0-9](?:[a-z0-9.-]*[a-z0-9])?", p.hostname):
            raise ValueError()
        if p.netloc not in (p.hostname, p.hostname + ":443"):
            raise ValueError()
    except (ValueError, UnicodeError):
        raise OAuthRejected("Invalid HTTPS endpoint") from None
    return value


@dataclass(frozen=True)
class ProviderConfig:
    authorization_endpoint: str
    token_endpoint: str
    client_id: str = field(repr=False)
    scopes: tuple[str, ...]
    allowed_endpoints: frozenset[str]
    approval: bool = False

    def __post_init__(self):
        if self.approval is not True:
            raise OAuthRejected("Explicit provider approval required")
        if not isinstance(self.allowed_endpoints, frozenset):
            raise OAuthRejected("Immutable endpoint allowlist required")
        _endpoint(self.authorization_endpoint, self.allowed_endpoints)
        _endpoint(self.token_endpoint, self.allowed_endpoints)
        if self.authorization_endpoint == self.token_endpoint:
            raise OAuthRejected("Authorization and token endpoints must differ")
        if (not isinstance(self.client_id, str)
                or not re.fullmatch(r"[A-Za-z0-9._~:-]{1,256}", self.client_id)):
            raise OAuthRejected("Explicit application identity required")
        if (not isinstance(self.scopes, tuple) or not self.scopes
                or len(set(self.scopes)) != len(self.scopes)
                or any(not isinstance(s, str) or not re.fullmatch(r"[A-Za-z0-9._:/-]{1,128}", s)
                       for s in self.scopes)):
            raise OAuthRejected("Explicit unique scopes required")


@dataclass(frozen=True)
class TokenResponse:
    """Synthetic transport response, not a credential store."""
    status: int
    url: str
    content_type: str
    body: bytes = field(repr=False)


@dataclass(frozen=True)
class _SessionToken:
    access_token: str = field(repr=False)
    expires_at: float


def _unique_pairs(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("Duplicate JSON member")
        result[key] = value
    return result


class MockOAuthSession:
    """Testable code/PKCE exchange state; only injected synthetic responses.

    A real transport is deliberately absent. A caller must explicitly approve
    the mock and supply a fixture transport; the production account button
    never creates this object. No token is written to disk or exported.
    """

    def __init__(self, config, transport, *, approved_mock=False, clock=time.monotonic):
        if approved_mock is not True or not isinstance(config, ProviderConfig):
            raise OAuthRejected("Explicit synthetic test approval required")
        if not callable(transport):
            raise OAuthRejected("Synthetic transport required")
        self.config = config
        self._transport = transport
        self._clock = clock
        self._attempt = None
        self._token = None

    @property
    def status(self):
        if self._token is not None and self._clock() < self._token.expires_at:
            return "Mock authorized — no PSN session"
        self._token = None
        return "Disconnected — no PSN session"

    def cancel(self):
        if self._attempt is not None:
            self._attempt.cancel()
        self._attempt = self._token = None

    def begin(self, port, *, ttl=120):
        """Generate an authorization URL only; never launch a browser."""
        self.cancel()
        self._attempt = CallbackAttempt(port, ttl=ttl, clock=self._clock)
        a = self._attempt
        return self.config.authorization_endpoint + "?" + urlencode({
            "response_type": "code",
            "client_id": self.config.client_id,
            "redirect_uri": a.redirect_uri,
            "scope": " ".join(self.config.scopes),
            "state": a.state,
            "code_challenge": a.challenge,
            "code_challenge_method": "S256",
        })

    def callback(self, host, target):
        if self._attempt is None:
            raise OAuthRejected("No active authorization attempt")
        a = self._attempt
        try:
            result = a.consume(host, target)
        except CallbackRejected:
            self.cancel()
            raise OAuthRejected("Authorization not accepted") from None
        self._attempt = None
        self._token = None
        try:
            # The caller-provided fixture receives the approved exact endpoint
            # and the code/verifier only; never a secret copied from an app.
            reply = self._transport(self.config.token_endpoint, {
                "grant_type": "authorization_code",
                "client_id": self.config.client_id,
                "redirect_uri": a.redirect_uri,
                "code": result.code,
                "code_verifier": result.verifier,
            })
            token = self._validate(reply)
            self._token = token
        except Exception:
            self.cancel()
            raise OAuthRejected("Token response not accepted") from None
        return self.status

    def _validate(self, reply):
        if (not isinstance(reply, TokenResponse)
                or reply.status != 200 or reply.url != self.config.token_endpoint
                or reply.content_type.split(";", 1)[0].strip().lower() != "application/json"
                or not isinstance(reply.body, bytes) or len(reply.body) > 65536):
            raise OAuthRejected("Invalid token response")
        data = json.loads(reply.body, object_pairs_hook=_unique_pairs)
        if not isinstance(data, dict) or "error" in data:
            raise OAuthRejected("Invalid token response")
        token, expiry, token_type, scope = (data.get(k) for k in (
            "access_token", "expires_in", "token_type", "scope"))
        if (not isinstance(token, str) or not 1 <= len(token) <= 8192
                or any(not 33 <= ord(c) <= 126 for c in token)
                or not isinstance(token_type, str) or token_type.lower() != "bearer"
                or type(expiry) is not int or not 1 <= expiry <= 86400
                or not isinstance(scope, str)
                or len(scope.split()) != len(set(scope.split()))
                or set(scope.split()) != set(self.config.scopes)):
            raise OAuthRejected("Invalid token response")
        # Never retain refresh tokens or any unrecognized response fields.
        return _SessionToken(token, self._clock() + expiry)
