"""Frozen/source GUI smoke: explicit synthetic level, stop/mute and exit.

Never opens a hardware device, records, plays or transmits audio.
"""
import time

from . import mic_meter
from .feature_gates import live_capabilities


def _check(condition, detail):
    if not condition:
        raise RuntimeError("Synthetic mic smoke failed: " + detail)


def run_mic_smoke(root, window_factory):
    created = []
    played = []

    class SyntheticMeter:
        def __init__(self):
            self.started = self.closed = False
            created.append(self)

        def start(self):
            self.started = True
            return "Synthetic QA input"

        def read_peak(self):
            _check(self.started and not self.closed, "read while inactive")
            return 0.5

        def close(self):
            self.closed = True

    def prohibit_device():
        raise AssertionError("Physical microphone is forbidden in synthetic smoke")

    original_loader = mic_meter._load_winmm
    mic_meter._load_winmm = prohibit_device
    app = None
    try:
        app = window_factory(root, mic_factory=SyntheticMeter, speaker_player=played.append)
        root.update_idletasks()
        root.update()
        _check(app.mic_diagnostic is None, "device opened during startup")
        _check(not played, "speaker played at startup")
        app.speaker_button.invoke()
        _check(len(played) == 1 and played[0][:4] == b"RIFF", "speaker test did not make local PCM")
        app.open_local_mic()
        root.update()
        diagnostic = app.mic_diagnostic
        _check(not created, "device opened without Start")
        diagnostic.start_button.invoke()
        _check(len(created) == 1 and created[0].started, "Start did not open fake input")
        deadline = time.monotonic() + 2.0
        while diagnostic.level.get() != 50 and time.monotonic() < deadline:
            root.update()
            time.sleep(.015)
        _check(diagnostic.level.get() == 50, "Tk level timer did not report 50%")
        diagnostic.stop_button.invoke()
        _check(created[0].closed and diagnostic.timer is None and diagnostic.level.get() == 0,
               "Stop left input or timer active")
        diagnostic.start_button.invoke()
        _check(len(created) == 2 and created[1].started, "restart failed")
        app.toggle_mute()
        _check(created[1].closed and diagnostic.timer is None, "mute did not close input")
        app.toggle_mute()
        _check(len(created) == 2, "unmute silently restarted input")
        diagnostic.start_button.invoke()
        _check(len(created) == 3 and created[2].started, "explicit restart failed")
        _check(not live_capabilities(), "live capability unexpectedly enabled")
        app.exit_app()
        _check(created[2].closed and app.mic_diagnostic is None, "exit left input active")
    finally:
        try:
            if app is None:
                root.destroy()
            elif not app.exiting:
                app.exit_app()
        finally:
            mic_meter._load_winmm = original_loader
