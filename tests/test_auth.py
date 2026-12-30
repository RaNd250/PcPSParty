import http.client
import webbrowser
import unittest
from pcpsparty.auth import (
    CallbackAttempt, CallbackRejected, MockLoopbackReceiver,
    OFFICIAL_ACCOUNT, open_official_signin, s256,
)
from urllib.parse import urlencode


class AuthTests(unittest.TestCase):
    def attempt(self):
        return CallbackAttempt(32123)

    def target(self, a, **params):
        return "/oauth/callback?" + urlencode({"state": a.state, **params})

    def test_browser_opener_exact_link(self):
        calls = []
        self.assertTrue(open_official_signin(lambda url, **kw: calls.append((url, kw)) or True))
        self.assertEqual(calls, [(OFFICIAL_ACCOUNT, {"new": 2})])
        def unavailable(*_args, **_kwargs):
            raise webbrowser.Error("No browser")
        self.assertFalse(open_official_signin(unavailable))

    def test_s256_rfc_example_and_randomness(self):
        self.assertEqual(s256("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"), "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM")
        a, b = self.attempt(), self.attempt()
        self.assertNotEqual(a.state, b.state)
        self.assertNotEqual(a.challenge, b.challenge)
        self.assertRegex(a.challenge, r"^[A-Za-z0-9_-]{43}$")

    def test_exact_host_path_and_one_use(self):
        a = self.attempt()
        target = self.target(a, code="mock-code")
        challenge = a.challenge
        for host, path in [("localhost:32123", target), ("127.0.0.1:32124", target),
                           (a.host, target.replace("/oauth/callback", "/other")),
                           (a.host, "http://" + a.host + target),
                           (a.host, target + "#fragment")]:
            with self.assertRaises(CallbackRejected):
                a.consume(host, path)
        result = a.consume(a.host, target)
        self.assertEqual(result.code, "mock-code")
        self.assertEqual(s256(result.verifier), challenge)
        self.assertNotIn("mock-code", repr(result))
        with self.assertRaises(CallbackRejected):
            a.consume(a.host, target)

    def test_mismatch_and_duplicate_malformed(self):
        a = self.attempt()
        bad = [
            "/oauth/callback?state=wrong&code=x",
            self.target(a, code="x") + "&code=y",
            self.target(a, code="x") + "&state=again",
            self.target(a, code="x") + "&error=denied",
            self.target(a, code="x") + "&unknown=1",
            self.target(a, code=""),
            "/oauth/callback?state=" + a.state + "&code=%zz",
            "/oauth/callback?state=" + a.state + "&code=%0A",
            "/oauth/callback?state=" + a.state + "&code=%FF",
            "/oauth/callback?state=" + a.state + "&code",
            self.target(a, code="x") + "\n",
        ]
        for target in bad:
            with self.assertRaises(CallbackRejected):
                a.consume(a.host, target)
        self.assertEqual(a.consume(a.host, self.target(a, code="valid")).code, "valid")

    def test_expiry_cancel_and_provider_error(self):
        now = [0]
        a = CallbackAttempt(32123, ttl=1, clock=lambda: now[0])
        target = self.target(a, code="x")
        now[0] = 1
        with self.assertRaises(CallbackRejected):
            a.consume(a.host, target)
        b = self.attempt()
        target = self.target(b, code="x")
        b.cancel()
        with self.assertRaises(CallbackRejected):
            b.consume(b.host, target)
        c = self.attempt()
        with self.assertRaises(CallbackRejected):
            c.consume(c.host, self.target(c, error="access_denied"))
        with self.assertRaises(CallbackRejected):
            c.consume(c.host, self.target(c, code="later"))

    def test_mock_listener_requires_explicit_approval(self):
        with self.assertRaises(ValueError):
            MockLoopbackReceiver()

    def test_real_loopback_mock_no_cache_headers_and_one_use(self):
        with MockLoopbackReceiver(approved_mock=True) as receiver:
            a = receiver.attempt
            host, port = receiver.server.server_address
            self.assertEqual(host, "127.0.0.1")
            params = self.target(a, code="mock-code")
            c = http.client.HTTPConnection(host, port, timeout=2)
            c.request("GET", params, headers={"Host": "localhost:" + str(port)})
            self.assertEqual(c.getresponse().status, 400)
            c.close()
            c = http.client.HTTPConnection(host, port, timeout=2)
            c.request("GET", params)
            response = c.getresponse()
            self.assertEqual(response.status, 200)
            self.assertEqual(response.getheader("Cache-Control"), "no-store")
            self.assertNotIn(b"mock-code", response.read())
            self.assertEqual(receiver.result.code, "mock-code")
            c.close()
            c = http.client.HTTPConnection(host, port, timeout=2)
            c.request("GET", params)
            self.assertEqual(c.getresponse().status, 400)
            c.close()
        self.assertIsNone(receiver.result)
