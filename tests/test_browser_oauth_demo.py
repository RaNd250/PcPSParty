"""Rehearse browser navigation against an isolated loopback fixture only."""
import http.client
import re
import unittest
from urllib.parse import urlsplit

from pcpsparty.oauth import OAuthRejected
from pcpsparty.oauth_demo import (
    CANCELLED, COMPLETE, DENIED, EXPIRED, FAILED, PENDING, LocalBrowserOAuthDemo,
)


def request(demo, method, target, *, body=None, headers=None):
    connection = http.client.HTTPConnection(demo.server.server_address[0],
                                            demo.server.server_address[1], timeout=3)
    try:
        connection.request(method, target, body=body, headers=headers or {})
        response = connection.getresponse()
        return response.status, dict(response.getheaders()), response.read()
    finally:
        connection.close()


def approve(demo, decision="approve"):
    parsed = urlsplit(demo.browser_url)
    status, headers, body = request(demo, "GET", parsed.path + "?" + parsed.query)
    assert status == 200 and headers["Cache-Control"] == "no-store"
    # The fixture has no external assets, input credential boxes, or provider links.
    assert b"SIMULATED" in body and b"No Sony sign-in" in body
    action = re.search(rb'action="([^"]+)"', body).group(1).decode("ascii")
    status, headers, body = request(demo, "POST", action,
                                    body="decision=" + decision, headers={
                                        "Content-Type": "application/x-www-form-urlencoded",
                                        "Origin": demo.origin,
                                    })
    assert status == 303
    return headers["Location"]


def redirect(demo, url):
    parsed = urlsplit(url)
    return request(demo, "GET", parsed.path + "?" + parsed.query)


class BrowserOAuthDemoTests(unittest.TestCase):
    def flow(self, **kw):
        demo = LocalBrowserOAuthDemo(approved_mock=True, **kw)
        self.addCleanup(demo.close)
        return demo

    def test_explicit_approval_external_opener_and_automatic_completion(self):
        with self.assertRaises(OAuthRejected):
            LocalBrowserOAuthDemo()
        with self.flow() as demo:
            opened = []
            self.assertTrue(demo.open(lambda url, **kw: opened.append((url, kw)) or True))
            self.assertEqual(opened, [(demo.browser_url, {"new": 2})])
            self.assertEqual(urlsplit(demo.browser_url).hostname, "127.0.0.1")
            self.assertEqual(demo.status, PENDING)
            callback = approve(demo)
            self.assertEqual(urlsplit(callback).netloc, demo.host)
            status, headers, body = redirect(demo, callback)
            self.assertEqual(status, 200)
            self.assertEqual(headers["Cache-Control"], "no-store")
            self.assertIn(b"No PSN session", body)
            self.assertNotIn(urlsplit(callback).query.encode("ascii"), body)
            self.assertEqual(demo.status, COMPLETE)
            self.assertIsNone(demo._session._token)
            self.assertEqual(demo._state, "")
            self.assertEqual(redirect(demo, callback)[0], 400)
            self.assertFalse(demo.open(lambda *_: self.fail("attempt ended")))
        self.assertFalse(demo.thread.is_alive())

    def test_manual_fallback_only_exact_current_synthetic_callback(self):
        with self.flow() as demo:
            callback = approve(demo)
            for bad in (
                callback.replace("127.0.0.1", "localhost"),
                callback.replace("http://", "https://"),
                callback.replace("/oauth/callback", "/different"),
                callback + "#fragment",
                callback + "&extra=1",
                "https://some-provider.example.invalid/callback?code=not-local",
            ):
                with self.assertRaises(OAuthRejected):
                    demo.complete_manual(bad)
                self.assertEqual(demo.status, PENDING)
            self.assertEqual(demo.complete_manual(callback), COMPLETE)
            with self.assertRaises(OAuthRejected):
                demo.complete_manual(callback)
            self.assertEqual(redirect(demo, callback)[0], 400)
            self.assertIsNone(demo._session._token)

    def test_decline_is_terminal(self):
        with self.flow() as demo:
            callback = approve(demo, "deny")
            self.assertEqual(redirect(demo, callback)[0], 200)
            self.assertEqual(demo.status, DENIED)
            self.assertEqual(redirect(demo, callback)[0], 400)

    def test_wrong_host_does_not_consume_and_tampered_code_fails_closed(self):
        with self.flow() as demo:
            callback = approve(demo)
            target = urlsplit(callback).path + "?" + urlsplit(callback).query
            self.assertEqual(request(demo, "GET", target, headers={"Host": "localhost"})[0], 400)
            self.assertEqual(demo.status, PENDING)
            wrong = re.sub(r"code=[^&]+", "code=wrong-synthetic-code", callback)
            self.assertEqual(redirect(demo, wrong)[0], 400)
            self.assertEqual(demo.status, FAILED)
            self.assertEqual(redirect(demo, callback)[0], 400)
            self.assertIsNone(demo._session._token)

    def test_tampered_state_rejected(self):
        with self.flow() as demo:
            callback = approve(demo)
            wrong = re.sub(r"state=[^&]+", "state=mismatch", callback)
            self.assertEqual(redirect(demo, wrong)[0], 400)
            self.assertEqual(demo.status, FAILED)

    def test_cancellation_and_expiry_reject_stale_callbacks(self):
        with self.flow() as demo:
            callback = approve(demo)
            demo.close()
            self.assertEqual(demo.status, CANCELLED)
            with self.assertRaises(OAuthRejected):
                demo.complete_manual(callback)
        now = [0]
        with self.flow(ttl=1, clock=lambda: now[0]) as demo:
            callback = approve(demo)
            now[0] = 2
            self.assertEqual(redirect(demo, callback)[0], 400)
            self.assertEqual(demo.status, EXPIRED)
            with self.assertRaises(OAuthRejected):
                demo.complete_manual(callback)

    def test_reject_callback_prior_to_user_decision(self):
        with self.flow() as demo:
            target = "/oauth/callback?state=" + demo._state + "&code=" + demo._code
            self.assertEqual(request(demo, "GET", target)[0], 400)
            self.assertEqual(demo.status, PENDING)

    def test_two_attempts_unique_and_other_attempt_not_accepted(self):
        with self.flow() as first, self.flow() as second:
            callback1 = approve(first)
            callback2 = approve(second)
            self.assertNotEqual(callback1, callback2)
            self.assertNotEqual(first._challenge, second._challenge)
            with self.assertRaises(OAuthRejected):
                second.complete_manual(callback1)
            self.assertEqual(second.complete_manual(callback2), COMPLETE)
            self.assertEqual(redirect(first, callback1)[0], 200)

    def test_cross_origin_decision_rejected(self):
        with self.flow() as demo:
            status, _, _ = request(demo, "POST", demo._approve, body="decision=approve",
                                   headers={"Content-Type": "application/x-www-form-urlencoded",
                                            "Origin": "https://example.invalid"})
            self.assertEqual(status, 400)
            self.assertEqual(demo.status, PENDING)
            self.assertEqual(redirect(demo, approve(demo))[0], 200)


if __name__ == "__main__":
    unittest.main()
