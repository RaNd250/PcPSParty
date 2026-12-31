"""Synthetic local QA smoke; never opens audio devices or network."""
import threading
from .party_audio import CapturePump, SpeakerSink, FRAME_BYTES


def run_party_audio_smoke():
    entered, release, stopped = threading.Event(), threading.Event(), threading.Event()
    frame = bytes(FRAME_BYTES)
    received = []

    class Capture:
        def start(self): return "synthetic"
        def poll(self):
            entered.set()
            assert release.wait(2)
            return frame
        def stop(self): stopped.set()
        def close(self): pass

    pump = CapturePump(Capture(), received.append)
    pump.start()
    assert entered.wait(2)
    errors = []

    def request_stop():
        try:
            pump.stop()
        except Exception as exc:
            errors.append(exc)

    worker = threading.Thread(target=request_stop)
    worker.start()
    try:
        assert pump._stop.wait(0.5)
    finally:
        release.set()
        worker.join(2)
    assert not worker.is_alive() and not errors
    assert stopped.is_set() and not received
    pump.close()

    written = threading.Event()
    output = []

    class Speaker:
        def start(self): pass
        def write(self, data):
            output.append(data)
            written.set()
        def close(self): pass

    speaker = SpeakerSink(Speaker())
    speaker.start()
    try:
        speaker.push(frame)
        assert written.wait(2)
    finally:
        speaker.close()
    assert output == [frame]
    assert speaker.stopping
    assert speaker.error is None
