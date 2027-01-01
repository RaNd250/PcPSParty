"""Offline tests for the native squadbridge binding and the party GUI section.

No network, no credentials and no native library required: when the shared
library happens to be built, the integration test exercises only the
fail-closed signed-out paths; when it is absent, loading must degrade to a
reason instead of raising. The Windows Tk lifecycle test follows the
repository's win32-only pattern.
"""
import re
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from pcpsparty import squadbridge

HEADER = Path(__file__).resolve().parent.parent / "native" / "chiaki-party" / "squadbridge.h"

MODULE_CODES = {
    name: value
    for name, value in vars(squadbridge).items()
    if name.startswith("SB_") and isinstance(value, int)
}


def header_codes():
    text = HEADER.read_text(encoding="utf-8")
    body = text[text.index("enum {"):text.index("};", text.index("enum {"))]
    return {name: int(value) for name, value in re.findall(r"(SB_[A-Z_]+)\s*=\s*(-?\d+)", body)}


class HeaderParityTests(unittest.TestCase):
    def test_every_code_matches_the_header(self):
        header = header_codes()
        self.assertTrue(header, "no SB_* codes found in squadbridge.h")
        for name, value in header.items():
            self.assertIn(name, MODULE_CODES, f"{name} missing from the binding")
            self.assertEqual(MODULE_CODES[name], value, f"{name} value drifted")

    def test_binding_has_no_extra_codes(self):
        self.assertEqual(set(MODULE_CODES), set(header_codes()))

    def test_every_code_has_a_human_message(self):
        for code in MODULE_CODES.values():
            self.assertIsInstance(squadbridge.error_text(code), str)


class PureHelperTests(unittest.TestCase):
    def test_parse_status(self):
        self.assertEqual(squadbridge.parse_status('{"signed_in":false}'),
                         {"signed_in": False})
        self.assertIsNone(squadbridge.parse_status(None))
        self.assertIsNone(squadbridge.parse_status(""))
        self.assertIsNone(squadbridge.parse_status("not json"))
        self.assertIsNone(squadbridge.parse_status("[1,2]"))

    def test_format_status(self):
        self.assertEqual(squadbridge.format_status(None), "no bridge")
        self.assertEqual(squadbridge.format_status({"signed_in": False}),
                         "signed out")
        self.assertEqual(
            squadbridge.format_status({"signed_in": True, "party": None}),
            "signed in — not in a party")
        live = {"signed_in": True, "party": {
            "stage": "live", "party_id": "42", "microphone_muted": True,
            "problem": None,
            "members": [{"online_id": "Me", "you": True},
                        {"online_id": 'Quote"Name', "you": False}]}}
        text = squadbridge.format_status(live)
        self.assertIn("party 42: live, mic muted", text)
        self.assertIn("Me (you)", text)
        self.assertIn("2:", text)
        failed = {"signed_in": True, "party": {
            "stage": "failed", "party_id": "7", "microphone_muted": True,
            "problem": "timeout", "members": []}}
        self.assertIn("timeout", squadbridge.format_status(failed))

    def test_parse_friends(self):
        self.assertEqual(
            squadbridge.parse_friends(
                '[{"account_id":"1","online_id":"a","online":true,'
                '"playing":""}]'),
            [{"account_id": "1", "online_id": "a", "online": True,
              "playing": ""}])
        self.assertEqual(squadbridge.parse_friends("[]"), [])
        self.assertIsNone(squadbridge.parse_friends(None))
        self.assertIsNone(squadbridge.parse_friends(""))
        self.assertIsNone(squadbridge.parse_friends("not json"))
        self.assertIsNone(squadbridge.parse_friends('{"signed_in":false}'))

    def test_parse_invitations(self):
        self.assertEqual(
            squadbridge.parse_invitations(
                '[{"kind":"party","session_id":"1","inviter":"a",'
                '"session_name":"","sent":0,"players":1,"max_players":0,'
                '"unread":true,"joining":"joinable"}]'),
            [{"kind": "party", "session_id": "1", "inviter": "a",
              "session_name": "", "sent": 0, "players": 1, "max_players": 0,
              "unread": True, "joining": "joinable"}])
        self.assertEqual(squadbridge.parse_invitations("[]"), [])
        self.assertIsNone(squadbridge.parse_invitations(None))
        self.assertIsNone(squadbridge.parse_invitations(""))
        self.assertIsNone(squadbridge.parse_invitations("not json"))
        self.assertIsNone(squadbridge.parse_invitations('{"signed_in":false}'))

    def test_parse_qr_state(self):
        self.assertEqual(
            squadbridge.parse_qr_state(
                '{"active":true,"attempt":1,"step":"awaiting_approval",'
                '"user_code":"123456","approval_url":"https://x.example",'
                '"expires_at":1735689600123,"failure":null}'),
            {"active": True, "attempt": 1, "step": "awaiting_approval",
             "user_code": "123456", "approval_url": "https://x.example",
             "expires_at": 1735689600123, "failure": None})
        self.assertEqual(squadbridge.parse_qr_state('{"active":false}'),
                         {"active": False})
        self.assertIsNone(squadbridge.parse_qr_state(None))
        self.assertIsNone(squadbridge.parse_qr_state(""))
        self.assertIsNone(squadbridge.parse_qr_state("not json"))
        self.assertIsNone(squadbridge.parse_qr_state('[{"active":false}]'))

    def test_qr_failure_text(self):
        self.assertIn("declined", squadbridge.qr_failure_text("declined"))
        self.assertIn("expired", squadbridge.qr_failure_text("expired"))
        self.assertIn("verification",
                      squadbridge.qr_failure_text("verification_required"))
        # Unknown kinds and missing values still produce readable text.
        self.assertIn("weird", squadbridge.qr_failure_text("weird"))
        self.assertTrue(squadbridge.qr_failure_text(None))
        self.assertTrue(squadbridge.qr_failure_text(""))

    def test_silence_frame_shape(self):
        frame = squadbridge.silence_frame()
        self.assertEqual(len(frame), squadbridge.SAMPLES_PER_FRAME * 2)
        self.assertEqual(set(frame), {0})

    def test_error_text_unknown(self):
        self.assertIn("999", squadbridge.error_text(999))


class DllDirectoryTests(unittest.TestCase):
    """The Windows runtime bundle keeps dependencies next to the bridge DLL."""

    def test_noop_off_windows(self):
        inst = squadbridge.SquadBridge.__new__(squadbridge.SquadBridge)
        inst._dll_dirs = []
        inst._register_dll_dir(Path("/tmp/bundle/squaddock_party_bridge_shared.dll"))
        self.assertEqual(inst._dll_dirs, [])

    def test_windows_registers_and_keeps_the_folder(self):
        inst = squadbridge.SquadBridge.__new__(squadbridge.SquadBridge)
        inst._dll_dirs = []
        calls = []
        with patch("pcpsparty.squadbridge.sys.platform", "win32"), \
                patch("pcpsparty.squadbridge.os.add_dll_directory",
                      lambda path: calls.append(path) or len(calls),
                      create=True):
            path = Path("/tmp/bundle/squaddock_party_bridge_shared.dll")
            inst._register_dll_dir(path)
        self.assertEqual(calls, [str(path.parent)])
        self.assertEqual(inst._dll_dirs, [1])


class FrozenBridgeDiscoveryTests(unittest.TestCase):
    """Frozen packages load only the bridge/ folder shipped beside the exe."""

    @staticmethod
    def frozen_at(root):
        return (patch("pcpsparty.squadbridge.sys.frozen", True, create=True),
                patch("pcpsparty.squadbridge.sys.executable",
                      str(root / "SquadDock.exe")))

    def test_bundled_bridge_folder_is_used(self):
        with tempfile.TemporaryDirectory() as tmp:
            # resolve(): Windows runners hand out 8.3 short TEMP paths
            # (RUNNER~1) while find_library resolves the exe path to its
            # long form; both sides must be normalized before comparing.
            root = Path(tmp).resolve()
            folder = root / "bridge"
            folder.mkdir()
            bundled = folder / "squaddock_party_bridge_shared.dll"
            bundled.write_bytes(b"MZ")
            # A stray copy beside the exe must be ignored in favour of the
            # bundle; an explicit path argument is also ignored when frozen,
            # so no external or tampered transport library can be selected.
            (root / "squaddock_party_bridge_shared.dll").write_bytes(b"MZ")
            frozen_attr, frozen_exe = self.frozen_at(root)
            with frozen_attr, frozen_exe:
                self.assertEqual(squadbridge.find_library(), bundled)
                self.assertEqual(squadbridge.find_library("/nonexistent/x.dll"),
                                 bundled)

    def test_missing_bundle_degrades_to_none(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp).resolve()
            frozen_attr, frozen_exe = self.frozen_at(root)
            with frozen_attr, frozen_exe:
                self.assertIsNone(squadbridge.find_library())
                bridge, reason = squadbridge.load()
                self.assertIsNone(bridge)
                self.assertTrue(reason)


class LibraryDegradationTests(unittest.TestCase):
    def test_explicit_missing_path(self):
        self.assertIsNone(squadbridge.find_library("/nonexistent/squaddock.so"))
        with self.assertRaises(squadbridge.BridgeUnavailable):
            squadbridge.SquadBridge("/nonexistent/squaddock.so")

    def test_try_open_never_raises(self):
        bridge, reason = squadbridge.load("/nonexistent/squaddock.so")
        self.assertIsNone(bridge)
        self.assertIn("not found", reason)

    def test_auto_load_is_fail_closed(self):
        """With or without a built library, load() degrades to a reason.

        When a library exists but the build lacks an HTTP provider (curl
        with WebSocket support), sb_open fails and the reason says so; the
        GUI must keep the section disabled in that case too.
        """
        bridge, reason = squadbridge.load()
        if bridge is None:
            self.assertIsInstance(reason, str)
            self.assertTrue(reason)
            return
        # A real, openable bridge: only signed-out, network-free paths here.
        # party_available depends on the build's provider stack (curl with
        # WebSocket, a peer-connection provider, Opus); the fail-closed
        # contract is that signed-out calls are rejected without network,
        # whatever the availability flag says.
        try:
            self.assertFalse(bridge.is_signed_in())
            self.assertIsInstance(bridge.party_available(), bool)
            self.assertEqual(bridge.join("1"), squadbridge.SB_ERR_NOT_SIGNED_IN)
            self.assertEqual(bridge.leave(), squadbridge.SB_ERR_NOT_IN_PARTY)
            self.assertEqual(bridge.enable_microphone(), squadbridge.SB_ERR_NOT_SIGNED_IN)
            self.assertEqual(bridge.mute(), squadbridge.SB_OK)
            self.assertEqual(bridge.send_microphone_frame(b"short"),
                             squadbridge.SB_ERR_INVALID_ARG)
            # Friends/party management is fail-closed while signed out:
            # rejected without any network call.
            friends, code = bridge.friends_json()
            self.assertIsNone(friends)
            self.assertEqual(code, squadbridge.SB_ERR_NOT_SIGNED_IN)
            invitations, code = bridge.invitations_json()
            self.assertIsNone(invitations)
            self.assertEqual(code, squadbridge.SB_ERR_NOT_SIGNED_IN)
            self.assertEqual(bridge.start_party(),
                             squadbridge.SB_ERR_NOT_SIGNED_IN)
            self.assertEqual(bridge.invite_friends("1"),
                             squadbridge.SB_ERR_NOT_SIGNED_IN)
            self.assertEqual(bridge.invite_friends(""),
                             squadbridge.SB_ERR_INVALID_ARG)
            # QR sign-in: the state is readable with no exchange running,
            # cancel is a safe no-op, and bad device names are refused
            # before a worker starts (all off the network).
            qr_state, code = bridge.qr_state()
            self.assertEqual(code, squadbridge.SB_OK)
            self.assertIsInstance(qr_state, dict)
            self.assertFalse(qr_state.get("active"))
            self.assertEqual(qr_state.get("step"), "preparing")
            bridge.qr_sign_in_cancel()
            self.assertEqual(bridge.qr_sign_in_start(""),
                             squadbridge.SB_ERR_INVALID_ARG)
            self.assertEqual(bridge.qr_sign_in_start("x" * 65),
                             squadbridge.SB_ERR_INVALID_ARG)
            self.assertEqual(bridge.qr_sign_in_start("\x01bad"),
                             squadbridge.SB_ERR_INVALID_ARG)
            # Accepting invitations is fail-closed while signed out.
            self.assertEqual(bridge.accept_invitation("game", "session-1"),
                             squadbridge.SB_ERR_NOT_SIGNED_IN)
            self.assertEqual(bridge.accept_invitation("party", "session-1"),
                             squadbridge.SB_ERR_NOT_SIGNED_IN)
            self.assertEqual(bridge.accept_invitation("bogus", "session-1"),
                             squadbridge.SB_ERR_INVALID_ARG)
            self.assertEqual(bridge.accept_invitation("game", ""),
                             squadbridge.SB_ERR_INVALID_ARG)
            status = bridge.status()
            self.assertIsInstance(status, dict)
            self.assertFalse(status.get("signed_in"))
        finally:
            bridge.close()
        self.assertTrue(bridge.closed)
        # Calls after close are inert, not crashes.
        self.assertEqual(bridge.join("1"), squadbridge.SB_ERR_NOT_OPEN)
        self.assertEqual(bridge.start_party(), squadbridge.SB_ERR_NOT_OPEN)
        self.assertEqual(bridge.invite_friends("1"), squadbridge.SB_ERR_NOT_OPEN)
        self.assertIsNone(bridge.status())
        self.assertEqual(bridge.friends_json(), (None, squadbridge.SB_ERR_NOT_OPEN))
        self.assertEqual(bridge.invitations_json(),
                         (None, squadbridge.SB_ERR_NOT_OPEN))
        self.assertEqual(bridge.qr_sign_in_start(), squadbridge.SB_ERR_NOT_OPEN)
        bridge.qr_sign_in_cancel()  # inert after close
        self.assertEqual(bridge.qr_state(), (None, squadbridge.SB_ERR_NOT_OPEN))
        self.assertEqual(bridge.accept_invitation("game", "1"),
                         squadbridge.SB_ERR_NOT_OPEN)


@unittest.skipUnless(sys.platform == "win32", "Windows Tk lifecycle only")
class WindowsPartyGuiTests(unittest.TestCase):
    def test_party_section_fail_closed_without_usable_bridge(self):
        import tkinter as tk
        from pcpsparty.gui import PartyWindow

        root = tk.Tk()
        app = None
        try:
            root.withdraw()
            # Deterministic offline failure; never discover an installed DLL.
            with patch.object(squadbridge, "load",
                              return_value=(None, "synthetic unavailable")):
                app = PartyWindow(root)
            root.update_idletasks()
            self.assertIsNone(app.party_bridge)
            buttons = (app.party_signout, app.party_join,
                       app.party_leave, app.party_mic, app.party_mute,
                       app.party_silence, app.party_create,
                       app.party_refresh_friends, app.party_invite,
                       app.party_refresh_invites, app.party_qr_signin,
                       app.party_qr_cancel, app.party_qr_open,
                       app.party_qr_copy, app.party_accept_invite,
                       app.party_speaker_button, app.party_speaker_mute)
            for button in buttons:
                self.assertEqual(str(button["state"]), "disabled")
            self.assertIn("Native bridge", app.party_status.get())
            # The QR panel stays grid-removed (hidden) without a bridge,
            # and the sign-in entry point is a no-op (fail-closed).
            self.assertEqual(app.party_qr_frame.winfo_manager(), "")
            app.party_qr_sign_in_clicked()
            self.assertEqual(app.party_qr_frame.winfo_manager(), "")
            self.assertEqual(app.party_note, "")
        finally:
            try:
                if app is not None:
                    app.exiting = True
                    app._close_party()
            finally:
                root.destroy()


if __name__ == "__main__":
    unittest.main()