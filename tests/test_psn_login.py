"""chiaki-ng-parity PSN sign-in unit tests. Fully offline: a fake transport
records requests and returns fixtures; no Sony endpoint is ever contacted.
Fixtures are synthetic and contain no real credentials or tokens.
"""
import base64
import json
import unittest
import urllib.parse

from pcpsparty import psn
from pcpsparty.psn import (
    PsnLogin, PsnLoginError, PsnRequest, PsnResponse,
    account_id_from_user_id, build_login_url, extract_redirect_code,
    urlopen_transport,
)
from pcpsparty.psn import REDIRECT_PAGE

FAKE_TOKEN = "synthetic-access-token"
FAKE_REFRESH = "synthetic-refresh-token"
FAKE_CODE = "synthetic-auth-code"
REDIRECT = psn.REDIRECT_PAGE + "?code=" + FAKE_CODE
BASIC = "Basic " + base64.b64encode(
    f"{psn.CLIENT_ID}:{psn.CLIENT_SECRET}".encode()).decode("ascii")


def token_body(**overrides):
    body = {"access_token": FAKE_TOKEN, "refresh_token": FAKE_REFRESH,
            "token_type": "bearer", "expires_in": 3600}
    body.update(overrides)
    return json.dumps(body).encode()


def account_body(user_id="1234567890123456789"):
    return json.dumps({"user_id": user_id, "country": "US"}).encode()


class FakeTransport:
    """Queued synthetic responses; records every request it receives."""

    def __init__(self, *replies):
        self.replies = list(replies)
        self.requests = []

    def __call__(self, request: PsnRequest) -> PsnResponse:
        self.requests.append(request)
        if not self.replies:
            raise AssertionError("No queued fixture response")
        return self.replies.pop(0)

    @property
    def token_request(self):
        return self.requests[0]

    @property
    def account_request(self):
        return self.requests[1]


def json_reply(body, status=200):
    return PsnResponse(status, "application/json", body)


class LoginUrlTests(unittest.TestCase):
    def test_authorize_url_matches_chiaki_ng_parameters(self):
        url = build_login_url()
        parsed = urllib.parse.urlsplit(url)
        self.assertEqual((parsed.scheme, parsed.hostname, parsed.path),
                         ("https", psn.AUTHORITY_HOST, "/2.0/oauth/authorize"))
        query = dict(urllib.parse.parse_qsl(parsed.query))
        self.assertEqual(query["response_type"], "code")
        self.assertEqual(query["client_id"], psn.CLIENT_ID)
        self.assertEqual(query["redirect_uri"], psn.REDIRECT_PAGE)
        self.assertEqual(query["scope"], " ".join(psn.SCOPES))
        self.assertEqual(query["service_entity"], "urn:service-entity:psn")
        self.assertEqual(query["prompt"], "always")
        self.assertEqual(query["smcid"], "remoteplay")
        duid = query["duid"]
        self.assertTrue(duid.startswith(psn.DUID_PREFIX))
        self.assertEqual(len(duid), len(psn.DUID_PREFIX) + 32)
        int(duid[len(psn.DUID_PREFIX):], 16)  # raises if not lowercase hex

    def test_duid_is_random_per_call(self):
        def duid(url):
            return dict(urllib.parse.parse_qsl(urllib.parse.urlsplit(url).query))["duid"]
        self.assertNotEqual(duid(build_login_url()), duid(build_login_url()))


class ExtractRedirectCodeTests(unittest.TestCase):
    def test_accepts_chiaki_ng_redirect_url(self):
        self.assertEqual(extract_redirect_code(REDIRECT), FAKE_CODE)

    def test_rejects_other_urls(self):
        for bad in ("https://example.invalid/?code=x",
                    REDIRECT_PAGE.replace("https:", "http:") + "?code=x",
                    "https://remoteplay.dl.playstation.net/remoteplay/other?code=x",
                    "https://remoteplay.dl.playstation.net/remoteplay/redirectX?code=x"):
            with self.subTest(url=bad):
                with self.assertRaises(PsnLoginError):
                    extract_redirect_code(bad)

    def test_tolerates_extra_query_fields_like_chiaki_ng(self):
        # chiaki-ng only reads "code"; other parameters do not invalidate it.
        self.assertEqual(
            extract_redirect_code(REDIRECT_PAGE + "?state=x&code=" + FAKE_CODE),
            FAKE_CODE)

    def test_rejects_missing_or_invalid_code(self):
        for bad in (REDIRECT_PAGE, REDIRECT_PAGE + "?code=",
                    REDIRECT_PAGE + "?error=access_denied",
                    REDIRECT_PAGE + "?code=" + "x" * 2049, None, 42, ""):
            with self.subTest(url=bad):
                with self.assertRaises(PsnLoginError):
                    extract_redirect_code(bad)

    def test_errors_never_echo_url_or_code(self):
        cases = (("https://remoteplay.dl.playstation.net/remoteplay/redirectX?code=SECRET",
                  "SECRET"),
                 (REDIRECT_PAGE + "?code=" + "x" * 2049, "x" * 64))
        for bad, forbidden in cases:
            with self.subTest(url=bad[:60]):
                try:
                    extract_redirect_code(bad)
                except PsnLoginError as exc:
                    self.assertNotIn(forbidden, str(exc))
                    self.assertNotIn("code=", str(exc))
                else:
                    self.fail("expected PsnLoginError")


class AccountIdTests(unittest.TestCase):
    def test_known_little_endian_vectors(self):
        # Independent of the implementation: 8-byte LE, then base64.
        self.assertEqual(account_id_from_user_id("1"), "AQAAAAAAAAA=")
        self.assertEqual(account_id_from_user_id("255"), "/wAAAAAAAAA=")
        self.assertEqual(account_id_from_user_id("1234567890123456789"),
                         "FYHpffQQIhE=")

    def test_rejects_invalid_user_ids(self):
        for bad in ("", "abc", "0", "-1", "1.5", "9" * 20, str(2 ** 63), None, 123):
            with self.subTest(user_id=bad):
                with self.assertRaises(PsnLoginError):
                    account_id_from_user_id(bad)


class CompleteLoginTests(unittest.TestCase):
    def login(self, *replies, clock=None):
        transport = FakeTransport(*replies)
        session = PsnLogin(transport, clock=clock or (lambda: 1000.0))
        return session, transport

    def test_full_flow_matches_chiaki_ng_requests(self):
        session, transport = self.login(json_reply(token_body()),
                                        json_reply(account_body()))
        account_id = session.complete_login(REDIRECT)
        self.assertEqual(account_id, "FYHpffQQIhE=")
        self.assertEqual(session.account_id, account_id)
        self.assertTrue(session.signed_in)
        self.assertEqual(session.expires_at, 1000.0 + 3600)

        token_request = transport.token_request
        self.assertEqual((token_request.method, token_request.url),
                         ("POST", psn.TOKEN_URL))
        self.assertIn(("Authorization", BASIC), token_request.headers)
        form = dict(urllib.parse.parse_qsl(token_request.body.decode("ascii")))
        self.assertEqual(form["grant_type"], "authorization_code")
        self.assertEqual(form["code"], FAKE_CODE)
        self.assertEqual(form["scope"], " ".join(psn.SCOPES))
        self.assertEqual(form["redirect_uri"], psn.REDIRECT_PAGE)
        self.assertNotIn("client_secret", form)  # chiaki-ng uses Basic auth only

        account_request = transport.account_request
        self.assertEqual((account_request.method, account_request.url),
                         ("GET", f"{psn.TOKEN_URL}/{FAKE_TOKEN}"))
        self.assertIn(("Authorization", BASIC), account_request.headers)

    def test_missing_redirect_url_never_reaches_transport(self):
        session, transport = self.login()
        with self.assertRaises(PsnLoginError):
            session.complete_login("https://example.invalid/")
        self.assertEqual(transport.requests, [])
        self.assertFalse(session.signed_in)

    def test_sony_error_response_is_sanitized_and_keeps_session_out(self):
        session, _ = self.login(json_reply(json.dumps(
            {"error": "invalid_grant", "error_description": "SECRET details"}).encode()))
        with self.assertRaises(PsnLoginError) as caught:
            session.complete_login(REDIRECT)
        message = str(caught.exception)
        self.assertIn("invalid_grant", message)
        self.assertNotIn("SECRET", message)
        self.assertFalse(session.signed_in)

    def test_unknown_error_shape_is_generic(self):
        session, _ = self.login(json_reply(b'{"error": {"nested": "SECRET"}}'))
        with self.assertRaises(PsnLoginError) as caught:
            session.complete_login(REDIRECT)
        self.assertIn("unspecified error", str(caught.exception))
        self.assertNotIn("SECRET", str(caught.exception))

    def test_http_error_and_bad_content_type_rejected(self):
        for reply in (json_reply(b"{}", status=400),
                      PsnResponse(200, "text/html", b"{}"),
                      PsnResponse(200, "application/json", b"not json"),
                      PsnResponse(200, "application/json", b"[1,2]"),
                      PsnResponse(200, "application/json", b"{}"),
                      PsnResponse(200, "application/json",
                                  json.dumps({"access_token": FAKE_TOKEN}).encode()),
                      PsnResponse(200, "application/json",
                                  token_body(expires_in="3600"))):
            with self.subTest(reply=reply.status):
                session, _ = self.login(reply)
                with self.assertRaises(PsnLoginError):
                    session.complete_login(REDIRECT)
                self.assertFalse(session.signed_in)

    def test_user_id_failure_keeps_tokens_like_chiaki_ng(self):
        session, _ = self.login(json_reply(token_body()),
                                json_reply(account_body("nope")))
        with self.assertRaises(PsnLoginError):
            session.complete_login(REDIRECT)
        self.assertTrue(session.signed_in)  # chiaki-ng stores tokens before user ID
        self.assertIsNone(session.account_id)

    def test_access_token_hidden_after_expiry_and_sign_out(self):
        now = [1000.0]
        session, _ = self.login(json_reply(token_body()), json_reply(account_body()),
                                clock=lambda: now[0])
        session.complete_login(REDIRECT)
        self.assertIsNotNone(session.access_token)
        now[0] += 3601  # past expires_in
        self.assertFalse(session.signed_in)
        self.assertIsNone(session.access_token)
        session.sign_out()
        self.assertIsNone(session.access_token)
        self.assertIsNone(session.account_id)
        self.assertFalse(session.signed_in)
        with self.assertRaises(PsnLoginError):
            session.refresh()

    def test_repr_does_not_expose_token_material(self):
        session, _ = self.login(json_reply(token_body()), json_reply(account_body()))
        session.complete_login(REDIRECT)
        request = PsnRequest("POST", psn.TOKEN_URL, (), body=FAKE_CODE.encode())
        self.assertNotIn(FAKE_CODE, repr(request))
        self.assertNotIn(FAKE_TOKEN, repr(PsnResponse(200, "application/json",
                                                      token_body())))


class RefreshTests(unittest.TestCase):
    def test_refresh_sends_refresh_token_grant(self):
        transport = FakeTransport(json_reply(token_body()),   # initial login: token
                                 json_reply(account_body()),  # initial login: user id
                                 json_reply(token_body(access_token=FAKE_TOKEN + "2",
                                                       refresh_token=FAKE_REFRESH + "2")))
        session = PsnLogin(transport, clock=lambda: 1000.0)
        session.complete_login(REDIRECT)
        session.refresh()
        form = dict(urllib.parse.parse_qsl(transport.requests[2].body.decode("ascii")))
        self.assertEqual(form["grant_type"], "refresh_token")
        self.assertEqual(form["refresh_token"], FAKE_REFRESH)
        self.assertEqual(form["scope"], " ".join(psn.SCOPES))
        self.assertEqual(session.access_token, FAKE_TOKEN + "2")
        self.assertTrue(session.signed_in)

    def test_refresh_without_stored_token_fails_offline(self):
        transport = FakeTransport()
        session = PsnLogin(transport)
        with self.assertRaises(PsnLoginError):
            session.refresh()
        self.assertEqual(transport.requests, [])


class DefaultTransportGuardTests(unittest.TestCase):
    def test_only_sony_https_authority_is_allowed(self):
        for url in ("http://auth.api.sonyentertainmentnetwork.com/2.0/oauth/token",
                    "https://auth.api.sonyentertainmentnetwork.com.evil.invalid/token",
                    "https://evil.invalid/",
                    "https://user:pass@auth.api.sonyentertainmentnetwork.com/token",
                    "https://auth.api.sonyentertainmentnetwork.com:8443/token"):
            with self.subTest(url=url):
                with self.assertRaises(PsnLoginError):
                    urlopen_transport(PsnRequest("POST", url, ()))

    def test_session_refuses_bad_transport(self):
        with self.assertRaises(PsnLoginError):
            PsnLogin(transport="not-callable")


if __name__ == "__main__":
    unittest.main()