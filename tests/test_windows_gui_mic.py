"""Actual Windows Tk lifecycle with a fake backend. No real device is opened."""
import sys
import time
import unittest
from unittest.mock import patch

from pcpsparty.feature_gates import live_capabilities
from pcpsparty.mic_meter import MicUnavailable


class FakeMeter:
    def __init__(self):
        self.started = self.closed = False
        self.peak = .5
        self.error = None
        self.close_error = None

    def start(self):
        self.started = True
        return "Synthetic input"

    def read_peak(self):
        if self.error:
            raise self.error
        assert self.started and not self.closed
        return self.peak

    def close(self):
        self.closed = True
        if self.close_error:
            raise self.close_error


@unittest.skipUnless(sys.platform == "win32", "Actual Windows Tk lifecycle only")
class WindowsMicGuiTests(unittest.TestCase):
    def setUp(self):
        import tkinter as tk
        from pcpsparty.gui import PartyWindow

        self.created = []
        self.root = tk.Tk()
        self.patch = patch("pcpsparty.mic_meter._load_winmm",
                           side_effect=AssertionError("Real device must not be accessed"))
        self.patch.start()
        self.addCleanup(self.patch.stop)
        try:
            self.app = PartyWindow(self.root, mic_factory=self.create_meter)
            self.root.update_idletasks()
            self.root.update()
        except BaseException:
            self.root.destroy()
            raise
        self.addCleanup(self.app.exit_app)

    def create_meter(self):
        meter = FakeMeter()
        self.created.append(meter)
        return meter

    def open(self):
        self.app.open_local_mic()
        self.root.update()
        return self.app.mic_diagnostic

    def start(self):
        diagnostic = self.open()
        diagnostic.start_button.invoke()
        self.assertTrue(self.created[-1].started)
        self.assertIn("Synthetic input", diagnostic.device.get())
        self.assertIn("MICROPHONE ON", diagnostic.status.get())
        self.assertIsNotNone(diagnostic.timer)
        self.assertEqual(live_capabilities(), frozenset())
        return diagnostic

    def wait(self, cond):
        deadline = time.monotonic() + 2
        while not cond() and time.monotonic() < deadline:
            self.root.update()
            time.sleep(.015)
        self.assertTrue(cond(), "Tk timer did not reach expected state")

    def test_start_required_and_local_level_then_stop(self):
        self.app.rooms.selection_set(0)
        self.app.join()
        diagnostic = self.open()
        self.assertEqual(self.created, [])
        self.assertEqual(str(diagnostic.stop_button["state"]), "disabled")
        diagnostic.start_button.invoke()
        self.wait(lambda: diagnostic.level.get() == 50)
        diagnostic.stop_button.invoke()
        self.assertTrue(self.created[-1].closed)
        self.assertEqual(diagnostic.level.get(), 0)
        self.assertIsNone(diagnostic.timer)
        self.assertIsNone(diagnostic.backend)
        self.assertEqual(len(self.created), 1)
        self.assertEqual(live_capabilities(), frozenset())

    def test_party_mute_stops_and_unmute_never_restarts(self):
        diagnostic = self.start()
        self.app.toggle_mute()
        self.assertTrue(self.created[0].closed)
        self.assertIsNone(diagnostic.timer)
        self.assertEqual(str(diagnostic.start_button["state"]), "disabled")
        self.app.toggle_mute()
        self.assertEqual(len(self.created), 1)
        diagnostic.start_button.invoke()
        self.assertEqual(len(self.created), 2)
        self.assertFalse(self.created[-1].closed)

    def test_dialog_close_and_room_leave_close_device(self):
        diagnostic = self.start()
        diagnostic.close()
        self.assertTrue(self.created[0].closed)
        self.assertIsNone(self.app.mic_diagnostic)
        self.start()
        self.app.leave()
        self.assertTrue(self.created[-1].closed)
        self.assertIsNone(self.app.mic_diagnostic)

    def test_main_hidden_stops_device(self):
        self.start()
        self.root.withdraw()
        self.root.update()
        self.assertTrue(self.created[-1].closed)
        self.assertIsNone(self.app.mic_diagnostic)

    def test_app_exit_stops_device(self):
        self.start()
        self.app.exit_app()
        self.assertTrue(self.created[-1].closed)

    def test_timeout_and_no_data(self):
        diagnostic = self.start()
        diagnostic.now = lambda: diagnostic.started_at + 31
        self.wait(lambda: self.created[-1].closed)
        self.assertIsNone(diagnostic.timer)
        self.assertIn("ended", diagnostic.status.get())
        # Restart requires a new explicit gesture.
        diagnostic.now = time.monotonic
        diagnostic.start_button.invoke()
        self.created[-1].peak = None
        diagnostic.now = lambda: diagnostic.last_data_at + 4
        self.wait(lambda: self.created[-1].closed)
        self.assertIn("No microphone data", diagnostic.status.get())

    def test_cleanup_error_exits_instead_of_hiding_active_device(self):
        diagnostic = self.start()
        self.created[-1].close_error = RuntimeError("fake driver close failure")
        diagnostic.stop_button.invoke()
        self.assertTrue(self.app.exiting)
        self.assertTrue(self.created[-1].closed)
        self.assertIsNone(self.app.mic_diagnostic)

    def test_driver_error_closes_device(self):
        diagnostic = self.start()
        self.created[-1].error = MicUnavailable("device unplugged")
        self.wait(lambda: self.created[-1].closed)
        self.assertIsNone(diagnostic.timer)
        self.assertEqual(diagnostic.level.get(), 0)


if __name__ == "__main__":
    unittest.main()
