"""Explicit, local-only browser rehearsal of an OAuth code/PKCE callback.

No Sony identity, network transport, real credentials or live provider.
The fixture opens only a randomized loopback URL and a synthetic approval page.
"""
import html
import json
import secrets
import threading
import time
import webbrowser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlencode, urlsplit

from .auth import CALLBACK_PATH, s256
from .oauth import MockOAuthSession, OAuthRejected, ProviderConfig, TokenResponse

AUTH = "https://squaddock.example.invalid/authorize"
TOKEN = "https://squaddock.example.invalid/token"
CLIENT = "squaddock-local-demo"
SCOPES = ("demo.read",)
PENDING = "Waiting for local browser approval… (no PSN session)"
COMPLETE = "Local demo completed automatically — no PSN session"
DENIED = "Local mock authorization declined — no PSN session"
FAILED = "Local mock callback rejected — no PSN session"
EXPIRED = "Local mock authorization expired — no PSN session"
CANCELLED = "Local mock authorization cancelled — no PSN session"


class LocalBrowserOAuthDemo:
    """One-use synthetic browser flow. Always close after terminal status."""

    def __init__(self, *, approved_mock=False, ttl=120, clock=time.monotonic):
        if approved_mock is not True or not 0 < ttl <= 300:
            raise OAuthRejected("Explicit local mock approval and valid lifetime required")
        self._lock = threading.RLock()
        self._closed = False
        self._status = PENDING
        self._clock = clock
        self._deadline = clock() + ttl
        self._nonce = secrets.token_urlsafe(24)
        self._code = secrets.token_urlsafe(32)
        self._decision = None
        self._callback = ""
        self._session = MockOAuthSession(
            ProviderConfig(AUTH, TOKEN, CLIENT, SCOPES, frozenset((AUTH, TOKEN)), approval=True),
            self._fixture_token, approved_mock=True, clock=clock,
        )
        self.server = ThreadingHTTPServer(("127.0.0.1", 0), self._handler())
        try:
            self.host = f"127.0.0.1:{self.server.server_address[1]}"
            self.origin = f"http://{self.host}"
            authorization_url = self._session.begin(self.server.server_address[1], ttl=ttl)
            query = parse_qs(urlsplit(authorization_url).query, strict_parsing=True)
            self._state = query["state"][0]
            self._challenge = query["code_challenge"][0]
            self._redirect = query["redirect_uri"][0]
            self._start = "/demo/authorize?" + urlencode({"nonce": self._nonce})
            self._approve = "/demo/decision?" + urlencode({"nonce": self._nonce})
            self.browser_url = self.origin + self._start
            self.thread = threading.Thread(
                target=self.server.serve_forever, kwargs={"poll_interval": .05}, daemon=True
            )
            self.thread.start()
        except BaseException:
            self._session.cancel()
            self.server.server_close()
            raise

    @property
    def status(self):
        with self._lock:
            if self._status == PENDING and self._clock() >= self._deadline:
                self._status = EXPIRED
                self._session.cancel()
            return self._status

    @property
    def pending(self):
        return not self._closed and self.status == PENDING

    def open(self, opener=None):
        """Explicit invocation only, never inspect browser or open Sony URLs."""
        with self._lock:
            if not self.pending:
                return False
            url = self.browser_url
        try:
            return bool((opener or webbrowser.open)(url, new=2))
        except (OSError, webbrowser.Error):
            return False

    def _fixture_token(self, endpoint, form):
        # A local fixture, not an HTTP request. Accept exactly the code generated
        # by our synthetic provider on this run and verify the PKCE challenge.
        if (endpoint != TOKEN or self._decision != "approve"
                or form["grant_type"] != "authorization_code"
                or form["client_id"] != CLIENT or form["redirect_uri"] != self._redirect
                or not secrets.compare_digest(form["code"], self._code)
                or not secrets.compare_digest(s256(form["code_verifier"]), self._challenge)):
            raise OAuthRejected("Synthetic token exchange not accepted")
        return TokenResponse(200, TOKEN, "application/json", json.dumps({
            "access_token": "local-demo-only",
            "token_type": "Bearer", "expires_in": 60, "scope": " ".join(SCOPES),
        }).encode("ascii"))

    def _decide(self, decision):
        with self._lock:
            if not self.pending or self._decision is not None:
                return None
            self._decision = decision
            params = {"state": self._state}
            if decision == "approve":
                params["code"] = self._code
            else:
                params["error"] = "access_denied"
            self._callback = CALLBACK_PATH + "?" + urlencode(params)
            return self.origin + self._callback

    def _complete(self, target):
        with self._lock:
            if not self.pending or self._decision is None:
                return None
            try:
                # The existing one-use attempt validates the exact host, redirect
                # path, query fields, expiry and state before fixture exchange.
                self._session.callback(self.host, target)
            except OAuthRejected:
                self._status = DENIED if self._decision == "deny" and target == self._callback else FAILED
            else:
                self._status = COMPLETE
            finally:
                # No access token remains after successful synthetic exchange.
                self._session.cancel()
                self._code = self._state = self._challenge = self._callback = ""
            return self._status

    def complete_manual(self, url):
        """One-time paste of this run's synthetic callback, never a Sony URL."""
        with self._lock:
            if (not self.pending or self._decision is None or not isinstance(url, str)
                    or len(url) > 4096 or url != self.origin + self._callback):
                raise OAuthRejected("Only the current local demo callback is accepted")
            return self._complete(self._callback)

    def _handler(self):
        owner = self

        class Handler(BaseHTTPRequestHandler):
            def setup(self):
                super().setup()
                self.connection.settimeout(2)  # Bound partial loopback requests.

            def log_message(self, *_):
                pass  # Never log callback targets, synthetic codes, or state.

            def _valid_host(self):
                return (
                    self.client_address[0] == "127.0.0.1"
                    and self.headers.get_all("Host") == [owner.host]
                    and len(self.path) <= 4096
                )

            def _send(self, status, body, *, content_type="text/plain; charset=utf-8", location=None):
                self.send_response(status)
                self.send_header("Content-Type", content_type)
                self.send_header("Content-Length", str(len(body)))
                self.send_header("Cache-Control", "no-store")
                self.send_header("Referrer-Policy", "no-referrer")
                self.send_header("X-Content-Type-Options", "nosniff")
                self.send_header("Content-Security-Policy",
                                 "default-src 'none'; form-action 'self'; frame-ancestors 'none'")
                if location:
                    self.send_header("Location", location)
                self.end_headers()
                self.wfile.write(body)

            def do_GET(self):
                if not self._valid_host() or not owner.pending:
                    return self._send(400, b"Local mock authorization not available.")
                if self.path == owner._start and owner._decision is None:
                    action = html.escape(owner._approve, quote=True)
                    page = (
                        "<!doctype html><meta charset=utf-8><title>SquadDock local demo</title>"
                        "<h1>SquadDock local OAuth rehearsal</h1>"
                        "<p>SIMULATED. No Sony sign-in, no account, no PSN connection.</p>"
                        "<p>Do not enter any credentials. This exercise runs only on this computer.</p>"
                        f'<form method="post" action="{action}">'
                        '<button name="decision" value="approve">Approve local demo</button> '
                        '<button name="decision" value="deny">Decline local demo</button></form>'
                    )
                    return self._send(200, page.encode("utf-8"), content_type="text/html; charset=utf-8")
                if not self.path.startswith(CALLBACK_PATH + "?"):
                    return self._send(400, b"Invalid local mock request.")
                status = owner._complete(self.path)
                if status == COMPLETE:
                    return self._send(200, b"Local mock callback accepted. Return to SquadDock. No PSN session.")
                if status == DENIED:
                    return self._send(200, b"Local mock declined. Return to SquadDock.")
                self._send(400, b"Local mock callback not accepted.")

            def do_POST(self):
                origin = self.headers.get_all("Origin") or []
                lengths = self.headers.get_all("Content-Length") or []
                if (not self._valid_host() or not owner.pending or self.path != owner._approve
                        or origin not in ([], [owner.origin])
                        or self.headers.get_all("Content-Type") != ["application/x-www-form-urlencoded"]
                        or lengths not in (["16"], ["13"])
                        or self.headers.get_all("Transfer-Encoding")):
                    return self._send(400, b"Invalid local mock approval.")
                try:
                    body = self.rfile.read(int(lengths[0]))
                except OSError:
                    return self._send(400, b"Invalid local mock approval.")
                choices = {b"decision=approve": "approve", b"decision=deny": "deny"}
                if body not in choices:
                    return self._send(400, b"Invalid local mock approval.")
                location = owner._decide(choices[body])
                if location is None:
                    return self._send(400, b"Local mock already completed.")
                self._send(303, b"Returning to SquadDock...", location=location)

        return Handler

    def close(self):
        with self._lock:
            if self._closed:
                return
            self._closed = True
            if self._status == PENDING:
                self._status = CANCELLED
            self._session.cancel()
            self._code = self._state = self._challenge = self._callback = self._nonce = ""
            self.browser_url = self._start = self._approve = ""
        # Stop listening without holding the callback lock.
        self.server.shutdown()
        self.server.server_close()
        self.thread.join(timeout=2)

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.close()
