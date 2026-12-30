import json
import unittest
from urllib.parse import parse_qs, urlencode, urlsplit

from pcpsparty.auth import s256
from pcpsparty.oauth import MockOAuthSession, OAuthRejected, ProviderConfig, TokenResponse

AUTH = "https://auth.example.invalid/authorize"
TOKEN = "https://auth.example.invalid/token"
ALLOW = frozenset((AUTH, TOKEN))
CLIENT = "synthetic-client"
SCOPES = ("demo.read",)


def provider(**kw):
    args = dict(authorization_endpoint=AUTH, token_endpoint=TOKEN, client_id=CLIENT,
                scopes=SCOPES, allowed_endpoints=ALLOW, approval=True)
    args.update(kw)
    return ProviderConfig(**args)


def response(**kw):
    body = dict(access_token="opaque-synthetic", token_type="Bearer", expires_in=60,
                scope="demo.read")
    body.update(kw)
    return TokenResponse(200, TOKEN, "application/json", json.dumps(body).encode())


class OAuthTests(unittest.TestCase):
    def begin(self, mock):
        url = mock.begin(32123)
        q = parse_qs(urlsplit(url).query)
        self.assertEqual(q["redirect_uri"], ["http://127.0.0.1:32123/oauth/callback"])
        self.assertEqual(q["code_challenge_method"], ["S256"])
        target = "/oauth/callback?" + urlencode({"state": q["state"][0], "code": "test-code"})
        return q, target

    def test_explicit_config_approval_and_exact_endpoints(self):
        bad = [
            {"approval": False},
            {"token_endpoint": TOKEN + "?x=1"},
            {"authorization_endpoint": "http://auth.example.invalid/authorize",
             "allowed_endpoints": frozenset(("http://auth.example.invalid/authorize", TOKEN))},
            {"token_endpoint": "https://user:pw@auth.example.invalid/token",
             "allowed_endpoints": frozenset((AUTH, "https://user:pw@auth.example.invalid/token"))},
            {"token_endpoint": "https://auth.example.invalid:444/token",
             "allowed_endpoints": frozenset((AUTH, "https://auth.example.invalid:444/token"))},
            {"client_id": ""},
            {"scopes": ("demo.read", "demo.read")},
        ]
        for spec in bad:
            with self.assertRaises(OAuthRejected):
                provider(**spec)
        self.assertNotIn(CLIENT, repr(provider()))
        with self.assertRaises(OAuthRejected):
            MockOAuthSession(provider(), lambda *_: response())

    def test_code_exchange_pkce_and_expiry(self):
        now = [0]
        calls = []
        mock = MockOAuthSession(provider(), lambda u, form: calls.append((u, form)) or response(),
                                approved_mock=True, clock=lambda: now[0])
        self.assertIn("Disconnected", mock.status)
        q, target = self.begin(mock)
        self.assertEqual(q["client_id"], [CLIENT])
        self.assertEqual(q["scope"], ["demo.read"])
        self.assertIn("Disconnected", mock.status)
        self.assertIn("Mock authorized", mock.callback("127.0.0.1:32123", target))
        self.assertEqual(len(calls), 1)
        endpoint, form = calls[0]
        self.assertEqual(endpoint, TOKEN)
        self.assertEqual(form["grant_type"], "authorization_code")
        self.assertEqual(form["code"], "test-code")
        self.assertEqual(s256(form["code_verifier"]), q["code_challenge"][0])
        with self.assertRaises(OAuthRejected):
            mock.callback("127.0.0.1:32123", target)
        self.assertEqual(len(calls), 1)
        now[0] = 60
        self.assertIn("Disconnected", mock.status)

    def test_bad_callback_does_not_exchange(self):
        calls = []
        mock = MockOAuthSession(provider(), lambda *_: calls.append(1) or response(),
                                approved_mock=True)
        _, target = self.begin(mock)
        with self.assertRaises(OAuthRejected):
            mock.callback("localhost:32123", target)
        self.assertEqual(calls, [])
        self.assertIn("Disconnected", mock.status)
        with self.assertRaises(OAuthRejected):
            mock.callback("127.0.0.1:32123", target)

    def test_fail_closed_token_responses(self):
        cases = [
            response(access_token=""),
            response(token_type="Basic"),
            response(scope="demo.read extra.write"),
            response(expires_in=0),
            response(expires_in=True),
            response(error="bad"),
            TokenResponse(302, TOKEN, "application/json", b"{}"),
            TokenResponse(200, "https://else.example.invalid/token", "application/json", b"{}"),
            TokenResponse(200, TOKEN, "text/html", b"<html>"),
            TokenResponse(200, TOKEN, "application/json", b'{"access_token":"x","access_token":"y"}'),
            TokenResponse(200, TOKEN, "application/json", b"invalid"),
        ]
        for reply in cases:
            mock = MockOAuthSession(provider(), lambda *_: reply, approved_mock=True)
            _, target = self.begin(mock)
            with self.assertRaises(OAuthRejected) as exc:
                mock.callback("127.0.0.1:32123", target)
            self.assertEqual(str(exc.exception), "Token response not accepted")
            self.assertIn("Disconnected", mock.status)

    def test_cancel_and_transport_exception(self):
        def failing(*_):
            raise RuntimeError("sensitive synthetic error")
        mock = MockOAuthSession(provider(), failing, approved_mock=True)
        _, target = self.begin(mock)
        with self.assertRaises(OAuthRejected) as exc:
            mock.callback("127.0.0.1:32123", target)
        self.assertNotIn("sensitive", str(exc.exception))
        self.assertIn("Disconnected", mock.status)
        _, target = self.begin(mock)
        mock.cancel()
        with self.assertRaises(OAuthRejected):
            mock.callback("127.0.0.1:32123", target)
