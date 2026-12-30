"""Browser sign-in entry and mock-only native-app OAuth groundwork.

No Sony app identity, token exchange, credential storage, or PSN session exists.
"""

import base64
import hashlib
import re
import secrets
import threading
import time
import webbrowser
from dataclasses import dataclass, field
from http.server import BaseHTTPRequestHandler, HTTPServer
from urllib.parse import parse_qsl, urlsplit

OFFICIAL_ACCOUNT = "https://id.sonyentertainmentnetwork.com/id/management_ca/"
DISCONNECTED = "Browser sign-in alone does not connect PcPSParty; authorized app credentials/scopes required."
CALLBACK_PATH = "/oauth/callback"


def open_official_signin(opener=None):
    """Call only from an explicit user's button press; never inspect browser state."""
    try:
        return bool((opener or webbrowser.open)(OFFICIAL_ACCOUNT, new=2))
    except (OSError, webbrowser.Error):
        return False


def s256(verifier):
    return base64.urlsafe_b64encode(hashlib.sha256(verifier.encode("ascii")).digest()).rstrip(b"=").decode("ascii")


class CallbackRejected(ValueError):
    """Generic errors only: do not include callback query contents."""


@dataclass(frozen=True)
class AuthorizationResult:
    code: str = field(repr=False)
    verifier: str = field(repr=False)


class CallbackAttempt:
    """One-use authorization attempt. State and verifier stay only in memory."""

    def __init__(self, port, *, ttl=120, clock=time.monotonic):
        if not isinstance(port, int) or not 1 <= port <= 65535:
            raise ValueError("Invalid callback port")
        if not 0 < ttl <= 300:
            raise ValueError("Invalid attempt lifetime")
        self.host = f"127.0.0.1:{port}"
        self.redirect_uri = f"http://{self.host}{CALLBACK_PATH}"
        self._state = secrets.token_urlsafe(32)
        self._verifier = secrets.token_urlsafe(48)
        self._clock = clock
        self._deadline = clock() + ttl
        self._closed = False
        self._lock = threading.Lock()

    @property
    def state(self):
        return self._state

    @property
    def challenge(self):
        return s256(self._verifier)

    def _clear(self):
        self._closed = True
        self._state = self._verifier = ""

    def cancel(self):
        with self._lock:
            self._clear()

    def consume(self, host, target):
        with self._lock:
            if self._closed or self._clock() >= self._deadline:
                self._clear()
                raise CallbackRejected("Attempt unavailable")
            if (host != self.host or not isinstance(target, str) or len(target) > 4096
                    or not target.startswith("/") or target.startswith("//")
                    or any(not 33 <= ord(c) <= 126 for c in target)):
                raise CallbackRejected("Invalid callback")
            try:
                parsed = urlsplit(target)
                if (parsed.scheme or parsed.netloc or parsed.path != CALLBACK_PATH or parsed.fragment
                        or re.search(r"%(?![0-9A-Fa-f]{2})", parsed.query)):
                    raise ValueError()
                pairs = parse_qsl(parsed.query, keep_blank_values=True, strict_parsing=True,
                                  max_num_fields=3, encoding="ascii", errors="strict")
                data = dict(pairs)
                if len(data) != len(pairs) or set(data) not in ({"state", "code"}, {"state", "error"}):
                    raise ValueError()
                if not all(v and len(v) <= 2048 and all(33 <= ord(c) <= 126 for c in v) for v in data.values()):
                    raise ValueError()
                if not secrets.compare_digest(data["state"].encode("ascii"), self._state.encode("ascii")):
                    raise ValueError()
            except (ValueError, UnicodeError):
                raise CallbackRejected("Invalid callback") from None
            if "error" in data:
                self._clear()
                raise CallbackRejected("Authorization cancelled or denied")
            result = AuthorizationResult(data["code"], self._verifier)
            self._clear()
            return result


class MockLoopbackReceiver:
    """Explicit test-only loopback receiver, never started from the account UI.

    An authorized provider integration must be separately reviewed before use.
    """

    def __init__(self, *, approved_mock=False, ttl=120):
        if not approved_mock:
            raise ValueError("Explicit local mock approval required")
        self.result = None
        self._closed = False
        owner = self

        class Handler(BaseHTTPRequestHandler):
            def setup(self):
                super().setup()
                self.connection.settimeout(2)  # Bound partial local HTTP requests.

            def log_message(self, *_):
                pass  # Never log request targets, states or authorization codes.

            def do_GET(self):
                hosts = self.headers.get_all("Host") or []
                try:
                    if self.client_address[0] != "127.0.0.1" or len(hosts) != 1:
                        raise CallbackRejected("Invalid callback")
                    owner.result = owner.attempt.consume(hosts[0], self.path)
                except CallbackRejected:
                    status, body = 400, b"Authorization not accepted."
                else:
                    status, body = 200, b"Local mock callback accepted. No PSN session."
                self.send_response(status)
                self.send_header("Content-Type", "text/plain; charset=utf-8")
                self.send_header("Content-Length", str(len(body)))
                self.send_header("Cache-Control", "no-store")
                self.send_header("Referrer-Policy", "no-referrer")
                self.send_header("Content-Security-Policy", "default-src 'none'")
                self.end_headers()
                self.wfile.write(body)

        self.server = HTTPServer(("127.0.0.1", 0), Handler)
        try:
            self.attempt = CallbackAttempt(self.server.server_address[1], ttl=ttl)
            self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)
            self.thread.start()
        except BaseException:
            self.server.server_close()
            raise

    def close(self):
        if not self._closed:
            self._closed = True
            self.attempt.cancel()
            self.server.shutdown()
            self.server.server_close()
            self.thread.join(timeout=2)
            self.result = None

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.close()
