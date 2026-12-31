"""PSN sign-in mirroring chiaki-ng's Remote Play OAuth flow (research only).

Faithful Python parity with chiaki-ng's PSN login (AGPL-3.0; see
``gui/include/psnaccountid.h``, ``gui/src/psnaccountid.cpp``,
``gui/src/psntoken.cpp`` and ``QmlBackend::psnLoginUrl`` /
``QmlBackend::initPsnAuth`` in the chiaki-ng repository):

1. Build Sony's OAuth authorize URL with chiaki-ng's public Remote Play
   client identity plus a random hole-punch ``duid`` and open it in the
   user's system browser.
2. The user signs in with PlayStation. The browser ends on
   ``https://remoteplay.dl.playstation.net/remoteplay/redirect?code=...``;
   the user copies that URL and pastes it back, exactly like chiaki-ng
   (this client registration has no app-controlled loopback redirect).
3. Exchange the code at Sony's token endpoint with HTTP Basic client
   authentication. No PKCE and no ``state`` parameter, same as chiaki-ng.
4. Fetch ``user_id`` and derive the account ID the same way chiaki-ng
   does: the value as 8 little-endian bytes, base64-encoded.
5. Support ``grant_type=refresh_token`` refresh; ``sign_out`` clears all
   in-memory token material.

Caveats that define this module's place in the project:

- The scopes are *Remote Play* scopes (client app, country config,
  desktop push notification websocket, remote-play session manager).
  They grant no PS Party access; party voice/text remains unimplemented
  and no sanctioned PSN party API exists.
- ``CLIENT_ID``/``CLIENT_SECRET`` are chiaki-ng's public Remote Play
  client identity. Using them from a non-Sony client is not a sanctioned
  integration, may violate Sony's terms, and can expose the user's
  account to enforcement. Keep this behind the research label, never
  present it as official, and keep the release gate in
  ``docs/psn-login-plan.md`` in force for any shipped build.
- Tokens exist in memory only. Never write them to disk, logs, exported
  diagnostics or repository fixtures, and never include codes or tokens
  in error messages.
"""

import base64
import json
import re
import secrets
import time
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass, field

CLIENT_ID = "ba495a24-818c-472b-b12d-ff231c1b5745"
CLIENT_SECRET = "mvaiZkRsAsI1IBkY"
AUTHORITY_HOST = "auth.api.sonyentertainmentnetwork.com"
TOKEN_URL = f"https://{AUTHORITY_HOST}/2.0/oauth/token"
REDIRECT_PAGE = "https://remoteplay.dl.playstation.net/remoteplay/redirect"
# chiaki-ng's Remote Play scope list, verbatim.
SCOPES = (
    "psn:clientapp",
    "referenceDataService:countryConfig.read",
    "pushNotification:webSocket.desktop.connect",
    "sessionManager:remotePlaySession.system.update",
)
# chiaki-ng hole-punch device UID prefix (libchiaki remote/holepunch.c).
DUID_PREFIX = "0000000700410080"

_LOGIN_QUERY = (
    ("service_entity", "urn:service-entity:psn"),
    ("response_type", "code"),
    ("client_id", CLIENT_ID),
    ("redirect_uri", REDIRECT_PAGE),
    ("scope", " ".join(SCOPES)),
    ("request_locale", "en_US"),
    ("ui", "pr"),
    ("service_logo", "ps"),
    ("layout_type", "popup"),
    ("smcid", "remoteplay"),
    ("prompt", "always"),
    ("PlatformPrivacyWs1", "minimal"),
)


class PsnLoginError(ValueError):
    """Generic, sanitized sign-in failure; never carries codes or tokens."""


@dataclass(frozen=True)
class PsnRequest:
    method: str
    url: str
    headers: tuple[tuple[str, str], ...]
    body: bytes | None = field(default=None, repr=False)


@dataclass(frozen=True)
class PsnResponse:
    status: int
    content_type: str
    body: bytes = field(default=b"", repr=False)


def build_login_url() -> str:
    """chiaki-ng ``psnLoginUrl()``: authorize URL plus a random duid."""
    duid = DUID_PREFIX + secrets.token_bytes(16).hex()
    query = urllib.parse.urlencode([*_LOGIN_QUERY, ("duid", duid)])
    return f"https://{AUTHORITY_HOST}/2.0/oauth/authorize?{query}"


def extract_redirect_code(pasted_url) -> str:
    """chiaki-ng ``initPsnAuth``: pull ``code`` from the pasted redirect URL.

    Error messages stay generic and never echo the URL or the code.
    """
    if not isinstance(pasted_url, str) or not 0 < len(pasted_url) <= 4096:
        raise PsnLoginError("Paste the full redirect URL from your browser's address bar.")
    if not pasted_url.startswith(REDIRECT_PAGE):
        raise PsnLoginError("That URL is not the PlayStation redirect page "
                            "(remoteplay.dl.playstation.net/remoteplay/redirect).")
    try:
        parsed = urllib.parse.urlsplit(pasted_url)
        if parsed.scheme != "https" or parsed.hostname != "remoteplay.dl.playstation.net" \
                or parsed.path != "/remoteplay/redirect" or parsed.fragment:
            raise ValueError()
        pairs = urllib.parse.parse_qsl(parsed.query, keep_blank_values=True,
                                       strict_parsing=True, max_num_fields=8,
                                       encoding="ascii", errors="strict")
        fields = dict(pairs)
        if len(fields) != len(pairs):
            raise ValueError()
    except (ValueError, UnicodeError):
        raise PsnLoginError("Invalid redirect URL.") from None
    code = fields.get("code", "")
    if not code or not 1 <= len(code) <= 2048 \
            or any(not 33 <= ord(c) <= 126 for c in code):
        raise PsnLoginError("The redirect URL carries no authorization code.")
    return code


def account_id_from_user_id(user_id) -> str:
    """chiaki-ng ``to_bytes_little_endian(stoll(user_id), 8)`` + base64."""
    if not isinstance(user_id, str) or not re.fullmatch(r"[0-9]{1,19}", user_id):
        raise PsnLoginError("Sony returned an invalid account identifier.")
    value = int(user_id)
    if not 0 < value < 2 ** 63:
        raise PsnLoginError("Sony returned an invalid account identifier.")
    return base64.b64encode(value.to_bytes(8, "little")).decode("ascii")


def _basic_auth_header() -> str:
    combined = f"{CLIENT_ID}:{CLIENT_SECRET}".encode("utf-8")
    return "Basic " + base64.b64encode(combined).decode("ascii")


def _check_endpoint(url: str) -> None:
    """Refuse anything that is not the single Sony auth authority over HTTPS."""
    try:
        parsed = urllib.parse.urlsplit(url)
        ok = (parsed.scheme == "https" and parsed.hostname == AUTHORITY_HOST
              and parsed.port in (None, 443) and not parsed.username
              and not parsed.password and not parsed.fragment)
    except (ValueError, UnicodeError):
        ok = False
    if not ok:
        raise PsnLoginError("Refusing a non-Sony auth endpoint.")


def urlopen_transport(request: PsnRequest, timeout: float = 15.0) -> PsnResponse:
    """Default live transport; HTTPS to the Sony auth authority only."""
    _check_endpoint(request.url)
    req = urllib.request.Request(request.url, data=request.body,
                                 headers=dict(request.headers), method=request.method)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            return PsnResponse(resp.status, resp.headers.get("Content-Type", ""),
                               resp.read(65536))
    except urllib.error.HTTPError as exc:
        content_type = exc.headers.get("Content-Type", "") if exc.headers else ""
        return PsnResponse(exc.code, content_type, exc.read(65536))


def _unique_pairs(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("Duplicate JSON member")
        result[key] = value
    return result


class PsnLogin:
    """chiaki-ng-parity OAuth state. Token material stays in memory only."""

    def __init__(self, transport=None, clock=time.time):
        if transport is not None and not callable(transport):
            raise PsnLoginError("Transport must be callable.")
        self._transport = transport or urlopen_transport
        self._clock = clock
        self._access_token: str | None = None
        self._refresh_token: str | None = None
        self._expires_at = 0.0
        self._account_id: str | None = None

    @property
    def signed_in(self) -> bool:
        return self._access_token is not None and self._clock() < self._expires_at

    @property
    def account_id(self) -> str | None:
        """chiaki-ng account ID (base64 of the 8 LE user_id bytes), if known."""
        return self._account_id

    @property
    def expires_at(self) -> float:
        return self._expires_at

    @property
    def access_token(self) -> str | None:
        """Read-only for a future Remote Play relay session, like chiaki-ng."""
        return self._access_token if self.signed_in else None

    def sign_out(self) -> None:
        self._access_token = self._refresh_token = None
        self._expires_at = 0.0
        self._account_id = None

    def complete_login(self, pasted_url: str) -> str:
        """chiaki-ng ``initPsnAuth``: code exchange, then account ID fetch.

        Returns the account ID. On a user-ID failure the stored tokens are
        kept (chiaki-ng behaves the same) and the error is raised.
        """
        code = extract_redirect_code(pasted_url)
        tokens = self._exchange({
            "grant_type": "authorization_code",
            "code": code,
            "scope": " ".join(SCOPES),
            "redirect_uri": REDIRECT_PAGE,
        })
        user_id = self._fetch_user_id(tokens[0])
        self._account_id = account_id_from_user_id(user_id)
        return self._account_id

    def refresh(self) -> None:
        """chiaki-ng ``PSNToken::RefreshPsnToken``."""
        if not self._refresh_token:
            raise PsnLoginError("No refresh token stored; sign in again.")
        self._exchange({
            "grant_type": "refresh_token",
            "refresh_token": self._refresh_token,
            "scope": " ".join(SCOPES),
            "redirect_uri": REDIRECT_PAGE,
        })

    def _exchange(self, form: dict) -> tuple[str, str | None]:
        _check_endpoint(TOKEN_URL)
        body = urllib.parse.urlencode(form).encode("ascii")
        request = PsnRequest("POST", TOKEN_URL, (
            ("Authorization", _basic_auth_header()),
            ("Content-Type", "application/x-www-form-urlencoded"),
            ("Accept", "application/json"),
        ), body)
        data = self._parse_json(self._transport(request), "token")
        if "error" in data:
            raise PsnLoginError(f"Sony sign-in failed: {_safe_error(data)}.")
        access = data.get("access_token")
        if (not isinstance(access, str) or not 1 <= len(access) <= 8192
                or any(not 33 <= ord(c) <= 126 for c in access)):
            raise PsnLoginError("Sony sign-in failed: invalid token response.")
        expiry = data.get("expires_in")
        if type(expiry) is not int or not 1 <= expiry <= 86400:
            raise PsnLoginError("Sony sign-in failed: invalid token response.")
        refresh = data.get("refresh_token")
        if refresh is not None and (not isinstance(refresh, str)
                                    or not 1 <= len(refresh) <= 8192):
            raise PsnLoginError("Sony sign-in failed: invalid token response.")
        self._access_token = access
        self._refresh_token = refresh if refresh is not None else self._refresh_token
        self._expires_at = self._clock() + expiry
        return access, refresh

    def _fetch_user_id(self, access_token: str) -> str:
        # chiaki-ng queries the token endpoint path with the access token.
        url = f"{TOKEN_URL}/{urllib.parse.quote(access_token, safe='')}"
        _check_endpoint(url)
        request = PsnRequest("GET", url, (
            ("Authorization", _basic_auth_header()),
            ("Accept", "application/json"),
        ))
        data = self._parse_json(self._transport(request), "account")
        user_id = data.get("user_id")
        if not isinstance(user_id, str) or not re.fullmatch(r"[0-9]{1,19}", user_id):
            raise PsnLoginError("Sony sign-in failed: invalid account response.")
        return user_id

    @staticmethod
    def _parse_json(reply: PsnResponse, stage: str) -> dict:
        if not isinstance(reply, PsnResponse) or not isinstance(reply.body, bytes) \
                or len(reply.body) > 65536:
            raise PsnLoginError(f"Sony {stage} response was invalid.")
        if reply.status != 200:
            raise PsnLoginError(f"Sony {stage} request failed (HTTP {reply.status}).")
        if reply.content_type.split(";", 1)[0].strip().lower() != "application/json":
            raise PsnLoginError(f"Sony {stage} response was invalid.")
        try:
            data = json.loads(reply.body, object_pairs_hook=_unique_pairs)
        except (ValueError, UnicodeError):
            raise PsnLoginError(f"Sony {stage} response was invalid.") from None
        if not isinstance(data, dict):
            raise PsnLoginError(f"Sony {stage} response was invalid.")
        return data


def _safe_error(data: dict) -> str:
    """Only a short lowercase OAuth error code may reach the UI/log."""
    error = data.get("error")
    if isinstance(error, str) and re.fullmatch(r"[a-z0-9_]{1,64}", error):
        return error
    return "unspecified error"