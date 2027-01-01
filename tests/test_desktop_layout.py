"""Real Tk layout checks with no native library, network or audio devices."""
import unittest
from unittest.mock import Mock, patch

try:
    import tkinter as tk
    from tkinter import ttk
except ImportError:
    tk = None


def descendants(parent):
    for child in parent.winfo_children():
        yield child
        yield from descendants(child)


@unittest.skipIf(tk is None, "Tk unavailable")
class DesktopTests(unittest.TestCase):
    def setUp(self):
        from pcpsparty import gui
        try:
            self.root = tk.Tk()
        except tk.TclError as exc:
            self.skipTest(str(exc))
        with patch.object(gui.squadbridge, "load", return_value=(None, "offline")), \
                patch.object(gui, "enumerate_mic_devices", return_value=[(3, "Input")]), \
                patch.object(gui, "enumerate_speaker_devices", return_value=[(5, "Output")]):
            self.app = gui.PartyWindow(self.root, party_capture_factory=Mock(),
                                       party_speaker_factory=Mock())
        self.addCleanup(self.app.exit_app)
        self.root.after_cancel(self.app.party_timer)
        self.app.party_timer = None
        self.root.update()

    def test_resize_all_pages_and_move_roster(self):
        app = self.app
        app.party_last_status = {"signed_in": True, "party": {"members": [
            {"online_id": "Local", "you": True}, {"online_id": "Peer", "muted": True}]}}
        # Windows can default to a maximum client width below 1100 on CI.
        # Allow this test window to extend beyond the desktop.
        self.root.maxsize(1600, 1200)
        for width, mode in ((630, "compact"), (820, "medium"), (1100, "wide"),
                            (819, "compact"), (1099, "medium")):
            self.root.geometry(f"{width}x420")
            app.tabs.select(0)
            self.root.update()
            self.assertEqual(self.root.winfo_width(), width)
            self.assertEqual(app.layout.mode, mode)
            self.assertEqual(bool(app.side.winfo_ismapped()), width >= 820)
            parent = app.inline if width < 820 else app.side.body
            labels = [w.cget("text") for w in descendants(parent) if isinstance(w, tk.Label)]
            self.assertEqual(labels, ["Local (you)", "Peer • muted"])
            for index, page in enumerate(app.pages):
                app.tabs.select(index)
                self.root.update()
                self.assertGreater(page.canvas.winfo_height(), 100)
                self.assertGreaterEqual(page.body.winfo_width(), page.body.winfo_reqwidth())
                self.assertLessEqual(app.tabs.winfo_rootx() + app.tabs.winfo_width(),
                                     self.root.winfo_rootx() + width)

    def test_shortcuts_and_scroll_to_focus(self):
        self.root.geometry("630x420")
        self.root.update()
        self.root.focus_force()
        self.root.update()
        for index in (3, 1, 2, 0):
            self.root.event_generate(f"<Control-Key-{index + 1}>")
            self.root.update()
            self.assertEqual(self.app.tabs.index("current"), index)
        self.app.overlay_button.focus_set()
        self.root.update()
        canvas = self.app.pages[0].canvas
        button = self.app.overlay_button
        self.assertGreater(canvas.yview()[0], 0)
        self.assertLessEqual(button.winfo_rooty() + button.winfo_height(),
                             canvas.winfo_rooty() + canvas.winfo_height())

    def test_conversation_has_no_working_send_or_call(self):
        buttons = [w for w in descendants(self.app.pages[1]) if isinstance(w, ttk.Button)]
        self.assertEqual([w.cget("text") for w in buttons], ["Send", "Message", "Call"])
        for button in buttons:
            self.assertTrue(button.instate(["disabled"]))
            self.assertFalse(button.cget("command"))

    def test_bridge_gates_and_friend_data(self):
        app = self.app
        self.assertTrue(app.party_qr_signin.instate(["disabled"]))
        self.assertFalse(app.party_qr_frame.winfo_manager())
        self.assertTrue(app.party_bridge_only.get())
        app.party_bridge = Mock()
        app._render_friends([{"account_id": "7", "online_id": "Friend"}])
        iid, = app.friends_tree.get_children()
        self.assertEqual(app.friends_tree.set(iid, "status"), "unknown")
        app.party_last_status = {"signed_in": True}
        app._refresh_party_buttons()
        self.assertTrue(app.party_create.instate(["!disabled"]))
        self.assertTrue(app.party_invite.instate(["disabled"]))
        app.party_last_status["party"] = {"stage": "live"}
        app._refresh_party_buttons()
        self.assertTrue(app.party_invite.instate(["!disabled"]))
        app.party_busy = True
        app._refresh_party_buttons()
        self.assertTrue(app.party_invite.instate(["disabled"]))

    def test_sign_out_clears_roster_and_cached_avatars(self):
        app = self.app
        app.party_bridge = Mock()
        app.party_last_status = {"signed_in": True, "party": {"members": [
            {"account_id": "7", "online_id": "Peer"}]}}
        app._avatar_bytes["7"] = b"invalid image"
        app._render_members()
        self.assertEqual(app.member_count, 1)
        with patch.object(app, "_party_call"):
            app.party_sign_out()
        self.assertFalse(app._avatar_bytes)
        self.assertEqual(app.member_count, 0)
        self.assertFalse(app._roster_key[1])

    def test_local_audio_uses_opened_device(self):
        app = self.app
        app.mic_device_box.current(1)
        app.speaker_device_box.current(1)
        self.assertEqual(app._selected_mic_device_id(), 3)
        self.assertEqual(app._selected_speaker_device_id(), 5)
        app.party_bridge = Mock()
        with patch("pcpsparty.gui.CapturePump") as factory:
            factory.return_value.start.return_value = "Actual input"
            app._start_party_capture()
            app.mic_device_box.current(0)
            self.assertIn("Actual input", app._audio_state_text())
            app._stop_party_capture()
            self.assertNotIn("Actual input", app._audio_state_text())
