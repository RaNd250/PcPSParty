"""Offline tests for party voice audio I/O; never load winmm or open devices.

The pure pumps run for real; the WinMM backends are driven through fake
API objects exactly like tests/test_mic_meter.py does.
"""
import ctypes as c
import threading
import time
import unittest
from unittest.mock import patch

from pcpsparty.party_audio import (
    CAPTURE_BUFFER_COUNT, CAPTURE_BUFFER_SAMPLES, FRAME_BYTES,
    SPEAKER_BUFFER_COUNT, SPEAKER_BUFFER_SAMPLES, CapturePump, FramePump,
    PartyAudioUnavailable, SpeakerSink, WindowsMicCaptureBackend,
    WindowsSpeakerBackend, WHDR_DONE, WAVE_MAPPER, WaveFormat, WaveHeader,
    WaveInCaps,
)


def wait_for(predicate, timeout=3.0):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if predicate():
            return True
        time.sleep(0.005)
    return predicate()


class FramePumpTests(unittest.TestCase):
    def test_frames_across_arbitrary_boundaries(self):
        pump = FramePump()
        payload = bytes(range(256)) * 40  # 10240 bytes
        emitted = []
        for i in range(0, len(payload), 700):  # odd, non-frame-sized chunks
            emitted.extend(pump.feed(payload[i:i + 700]))
        self.assertTrue(all(len(f) == FRAME_BYTES for f in emitted))
        self.assertEqual(b"".join(emitted), payload[:len(emitted) * FRAME_BYTES])
        self.assertEqual(pump.pending, len(payload) % FRAME_BYTES)

    def test_empty_feed_and_reset(self):
        pump = FramePump()
        self.assertEqual(pump.feed(b""), [])
        self.assertEqual(pump.feed(b"\x01" * 100), [])
        self.assertEqual(pump.pending, 100)
        pump.reset()
        self.assertEqual(pump.pending, 0)

    def test_whole_frames_emit_immediately(self):
        pump = FramePump()
        frames = pump.feed(b"\x00" * (FRAME_BYTES * 3))
        self.assertEqual(len(frames), 3)
        self.assertEqual(pump.pending, 0)


class FakeCapture:
    def __init__(self, chunks=()):
        self.chunks = list(chunks)
        self.started = self.stopped = self.closed = False
        self.polled = 0

    def start(self):
        self.started = True
        return "Fake mic"

    def poll(self):
        self.polled += 1
        return self.chunks.pop(0) if self.chunks else b""

    def stop(self):
        self.stopped = True

    def close(self):
        self.closed = True


class CapturePumpTests(unittest.TestCase):
    def test_start_emits_reassembled_frames(self):
        frame_a = b"\x01" * FRAME_BYTES
        frame_b = b"\x02" * FRAME_BYTES
        backend = FakeCapture([frame_a[:1000], frame_a[1000:] + frame_b[:500],
                               frame_b[500:]])
        got = []
        pump = CapturePump(backend, got.append, poll_interval=0.005)
        self.assertEqual(pump.start(), "Fake mic")
        self.assertTrue(backend.started)
        self.assertTrue(wait_for(lambda: len(got) == 2))
        pump.close()
        self.assertEqual(got, [frame_a, frame_b])
        self.assertTrue(backend.stopped and backend.closed)
        self.assertFalse(pump.running)
        self.assertIsNone(pump.error)

    def test_stop_drops_the_partial_tail(self):
        backend = FakeCapture([b"\x01" * 100])
        got = []
        pump = CapturePump(backend, got.append, poll_interval=0.005)
        pump.start()
        self.assertTrue(wait_for(lambda: backend.polled >= 1))
        pump.stop()
        self.assertEqual(got, [])  # 100 bytes never form a full frame
        self.assertEqual(pump._pump.pending, 0)
        self.assertTrue(backend.stopped)

    def test_poll_error_stops_the_session(self):
        class Broken(FakeCapture):
            def poll(self):
                self.polled += 1
                raise RuntimeError("driver went away")

        backend = Broken()
        pump = CapturePump(backend, lambda _f: None, poll_interval=0.005)
        pump.start()
        self.assertTrue(wait_for(lambda: pump.error is not None))
        self.assertIn("driver went away", pump.error)
        self.assertFalse(pump.running)
        pump.close()

    def test_frame_error_stops_the_session(self):
        backend = FakeCapture([b"\x00" * FRAME_BYTES])

        def send(_frame):
            raise OSError("bridge send failed")

        pump = CapturePump(backend, send, poll_interval=0.005)
        pump.start()
        self.assertTrue(wait_for(lambda: pump.error is not None))
        self.assertIn("bridge send failed", pump.error)
        pump.close()

    def _request_stop_while_blocked(self, pump, entered, release):
        self.assertTrue(entered.wait(2))
        errors = []
        def stop():
            try:
                pump.stop()
            except Exception as exc:
                errors.append(exc)
        stopper = threading.Thread(target=stop)
        stopper.start()
        try:
            self.assertTrue(wait_for(pump._stop.is_set, timeout=0.5))
        finally:
            release.set()
            stopper.join(2)
        self.assertFalse(stopper.is_alive())
        self.assertEqual(errors, [])

    def test_stop_during_poll_discards_returned_frames(self):
        entered, release = threading.Event(), threading.Event()
        class Blocked(FakeCapture):
            def poll(self):
                entered.set()
                if not release.wait(2):
                    raise RuntimeError("test release timed out")
                return b"\x01" * FRAME_BYTES
        backend = Blocked()
        got = []
        pump = CapturePump(backend, got.append, poll_interval=0.005)
        pump.start()
        try:
            self._request_stop_while_blocked(pump, entered, release)
            self.assertEqual(got, [])
        finally:
            release.set()
            pump.close()

    def test_stop_between_frames_discards_remaining_frames(self):
        entered, release = threading.Event(), threading.Event()
        frame = b"\x02" * FRAME_BYTES
        got = []
        def send(data):
            got.append(data)
            if len(got) == 1:
                entered.set()
                if not release.wait(2):
                    raise RuntimeError("test release timed out")
        pump = CapturePump(FakeCapture([frame * 3]), send, poll_interval=0.005)
        pump.start()
        try:
            self._request_stop_while_blocked(pump, entered, release)
            self.assertEqual(got, [frame])
        finally:
            release.set()
            pump.close()

    def test_poll_failure_stops_backend_without_explicit_close(self):
        class Broken(FakeCapture):
            def poll(self):
                raise RuntimeError("driver gone")
        backend = Broken()
        pump = CapturePump(backend, lambda _f: None, poll_interval=0.005)
        pump.start()
        try:
            self.assertTrue(wait_for(lambda: backend.stopped, timeout=0.5))
            self.assertIn("driver gone", pump.error)
        finally:
            pump.close()

    def test_double_start_and_reuse_are_refused(self):
        pump = CapturePump(FakeCapture(), lambda _f: None, poll_interval=0.005)
        pump.start()
        with self.assertRaises(PartyAudioUnavailable):
            pump.start()
        pump.close()
        with self.assertRaises(PartyAudioUnavailable):
            pump.start()


class FakeSpeaker:
    def __init__(self, fail=False):
        self.writes = []
        self.fail = fail
        self.started = self.closed = False
        self.lock = threading.Lock()

    def start(self):
        self.started = True

    def write(self, data):
        if self.fail:
            raise OSError("device gone")
        with self.lock:
            self.writes.append(data)

    def stop(self):
        pass

    def close(self):
        self.closed = True


class SpeakerSinkTests(unittest.TestCase):
    def test_pushed_frames_reach_the_backend(self):
        backend = FakeSpeaker()
        sink = SpeakerSink(backend)
        sink.start()
        self.assertTrue(backend.started)
        frames = [bytes([i]) * FRAME_BYTES for i in range(1, 4)]
        for frame in frames:
            sink.push(frame)
        self.assertTrue(wait_for(lambda: sum(len(w) for w in backend.writes)
                                 == 3 * FRAME_BYTES))
        sink.close()
        self.assertEqual(sink.written_frames, 3)
        self.assertEqual(sink.dropped_frames, 0)
        self.assertTrue(backend.closed)
        self.assertIsNone(sink.error)

    def test_overflow_drops_the_oldest_frames(self):
        sink = SpeakerSink(FakeSpeaker(), max_frames=2)  # writer never started
        for i in range(5):
            sink.push(bytes([i]) * FRAME_BYTES)
        self.assertEqual(sink.dropped_frames, 3)
        self.assertEqual(list(sink._queue), [bytes([3]) * FRAME_BYTES,
                                             bytes([4]) * FRAME_BYTES])

    def test_push_after_stop_is_ignored(self):
        sink = SpeakerSink(FakeSpeaker())
        sink.stop()
        sink.push(b"\x00" * FRAME_BYTES)
        self.assertEqual(list(sink._queue), [])

    def test_write_error_surfaces_and_stop_is_synchronous(self):
        sink = SpeakerSink(FakeSpeaker(fail=True))
        sink.start()
        sink.push(b"\x00" * FRAME_BYTES)
        self.assertTrue(wait_for(lambda: sink.error is not None))
        self.assertIn("device gone", sink.error)
        sink.close()

    def test_close_does_not_close_driver_while_writer_is_blocked(self):
        entered = threading.Event()
        release = threading.Event()

        class BlockedSpeaker(FakeSpeaker):
            def write(self, data):
                entered.set()
                release.wait(5)
                super().write(data)

        backend = BlockedSpeaker()
        sink = SpeakerSink(backend)
        sink.start()
        sink.push(b"\x00" * FRAME_BYTES)
        self.assertTrue(entered.wait(2))
        try:
            with self.assertRaisesRegex(PartyAudioUnavailable, "speaker thread"):
                sink.close()
            self.assertFalse(backend.closed)
            self.assertTrue(sink.stopping)
        finally:
            release.set()
            sink.close()
        self.assertTrue(backend.closed)

    def test_double_start_is_refused(self):
        sink = SpeakerSink(FakeSpeaker())
        sink.start()
        with self.assertRaises(PartyAudioUnavailable):
            sink.start()
        sink.close()


# --- WinMM fake-driver tests ----------------------------------------------

class CaptureDriver:
    """Fake waveIn API shaped like tests/test_mic_meter.py's Driver."""

    def __init__(self):
        self.calls = []
        self.pending = {}
        self.fail = {}
        self.format = None

    def result(self, name):
        self.calls.append(name)
        return self.fail.get(name, 0)

    def waveInOpen(self, handle, dev, fmt, cb, instance, flags):
        assert dev == WAVE_MAPPER and cb == instance == flags == 0
        f = c.cast(fmt, c.POINTER(WaveFormat)).contents
        self.format = (f.wFormatTag, f.nChannels, f.nSamplesPerSec,
                       f.nAvgBytesPerSec, f.nBlockAlign, f.wBitsPerSample,
                       f.cbSize)
        rc = self.result("open")
        if not rc:
            c.cast(handle, c.POINTER(c.c_void_p))[0] = 321
        return rc

    def waveInGetDevCapsW(self, handle, caps, size):
        assert handle == 321 and size == c.sizeof(WaveInCaps)
        cap = c.cast(caps, c.POINTER(WaveInCaps)).contents
        for i, char in enumerate("Synthetic mic"):
            cap.szPname[i] = ord(char)
        return self.result("caps")

    def _header(self, ptr):
        return c.cast(ptr, c.POINTER(WaveHeader)).contents

    def waveInPrepareHeader(self, handle, ptr, size):
        header = self._header(ptr)
        assert not header.dwFlags
        rc = self.result("prepare")
        if not rc:
            header.dwFlags = 2  # WHDR_PREPARED
        return rc

    def waveInAddBuffer(self, handle, ptr, size):
        header = self._header(ptr)
        assert header.dwFlags & 2
        rc = self.result("add")
        if not rc:
            # The real driver takes ownership and clears WHDR_DONE.
            header.dwFlags = 2
            self.pending[c.addressof(header)] = header
        return rc

    def waveInStart(self, handle):
        assert len(self.pending) == CAPTURE_BUFFER_COUNT
        return self.result("start")

    def feed(self, values, done=True, nbytes=None):
        header = next(iter(self.pending.values()))
        samples = (c.c_int16 * CAPTURE_BUFFER_SAMPLES).from_address(header.lpData)
        for i, value in enumerate(values):
            samples[i] = value
        header.dwBytesRecorded = len(values) * 2 if nbytes is None else nbytes
        if done:
            header.dwFlags = 2 | WHDR_DONE
            self.pending.pop(c.addressof(header))

    def complete_first(self, value):
        """Fill and complete the first pending buffer without the feed helper."""
        header = next(iter(self.pending.values()))
        samples = (c.c_int16 * CAPTURE_BUFFER_SAMPLES).from_address(header.lpData)
        for i in range(CAPTURE_BUFFER_SAMPLES):
            samples[i] = value
        header.dwBytesRecorded = CAPTURE_BUFFER_SAMPLES * 2
        header.dwFlags = 2 | WHDR_DONE
        self.pending.pop(c.addressof(header))

    def waveInStop(self, handle):
        return self.result("stop")

    def waveInReset(self, handle):
        rc = self.result("reset")
        if not rc:
            for header in self.pending.values():
                header.dwFlags = 2 | WHDR_DONE
            self.pending.clear()
        return rc

    def waveInUnprepareHeader(self, handle, ptr, size):
        header = self._header(ptr)
        header.dwFlags = 0
        return self.result("unprepare")

    def waveInClose(self, handle):
        return self.result("close") or (33 if self.pending else 0)


class WindowsMicCaptureBackendTests(unittest.TestCase):
    def setUp(self):
        self.driver = CaptureDriver()
        self.backend = WindowsMicCaptureBackend(api=self.driver)

    def tearDown(self):
        if not self.backend.dead and self.backend.handle.value:
            self.backend.close()

    def test_start_opens_48k_mono_and_reports_the_device(self):
        self.assertEqual(self.backend.start(), "Synthetic mic")
        self.assertEqual(self.driver.format, (1, 1, 48000, 96000, 2, 16, 0))
        self.assertTrue(self.backend.running)

    def test_poll_returns_done_bytes_and_requeues(self):
        self.backend.start()
        self.driver.complete_first(3)
        data = self.backend.poll()
        self.assertEqual(len(data), FRAME_BYTES)
        samples = (c.c_int16 * CAPTURE_BUFFER_SAMPLES).from_buffer_copy(data)
        self.assertEqual(set(samples), {3})
        # Every buffer is back with the driver: none done, none recorded.
        self.assertEqual(len(self.driver.pending), CAPTURE_BUFFER_COUNT)
        self.assertTrue(all(not (h.dwFlags & WHDR_DONE)
                            for h in self.driver.pending.values()))
        self.assertEqual(self.backend.poll(), b"")

    def test_partial_and_full_buffers_concatenate_in_order(self):
        self.backend.start()
        headers = list(self.driver.pending.values())
        h0, h1 = headers[0], headers[1]
        s0 = (c.c_int16 * CAPTURE_BUFFER_SAMPLES).from_address(h0.lpData)
        s1 = (c.c_int16 * CAPTURE_BUFFER_SAMPLES).from_address(h1.lpData)
        s0[0], s0[99] = 11, 12
        for i in range(CAPTURE_BUFFER_SAMPLES):
            s1[i] = 21
        h0.dwBytesRecorded = 200
        h0.dwFlags = 2 | WHDR_DONE
        h1.dwBytesRecorded = CAPTURE_BUFFER_SAMPLES * 2
        h1.dwFlags = 2 | WHDR_DONE
        for h in (h0, h1):
            self.driver.pending.pop(c.addressof(h))
        data = self.backend.poll()
        self.assertEqual(len(data), 200 + FRAME_BYTES)
        self.assertEqual(int.from_bytes(data[:2], "little", signed=True), 11)
        self.assertEqual(int.from_bytes(data[200:202], "little", signed=True), 21)

    def test_oversized_buffer_fails_closed(self):
        self.backend.start()
        self.driver.feed([], nbytes=FRAME_BYTES + 2)
        with self.assertRaises(PartyAudioUnavailable):
            self.backend.poll()

    def test_odd_buffer_fails_closed(self):
        self.backend.start()
        self.driver.feed([], nbytes=3)
        with self.assertRaises(PartyAudioUnavailable):
            self.backend.poll()

    def test_poll_without_start_raises(self):
        with self.assertRaises(PartyAudioUnavailable):
            self.backend.poll()

    def test_stop_then_poll_raises(self):
        self.backend.start()
        self.backend.stop()
        self.assertFalse(self.backend.running)
        with self.assertRaises(PartyAudioUnavailable):
            self.backend.poll()

    def test_close_failure_kills_the_backend(self):
        self.backend.start()
        self.driver.fail["close"] = 33
        with self.assertRaises(PartyAudioUnavailable):
            self.backend.close()
        self.assertTrue(self.backend.dead)
        with self.assertRaises(PartyAudioUnavailable):
            self.backend.start()
        with self.assertRaises(PartyAudioUnavailable):
            self.backend.close()

    def test_non_windows_default_backend_refuses(self):
        with patch("pcpsparty.party_audio.sys.platform", "linux"):
            with self.assertRaises(PartyAudioUnavailable):
                WindowsMicCaptureBackend()


class SpeakerDriver:
    """Fake waveOut API; records every waveOutWrite payload."""

    def __init__(self):
        self.calls = []
        self.fail = {}
        self.format = None
        self.headers = []
        self.written = []

    def result(self, name):
        self.calls.append(name)
        return self.fail.get(name, 0)

    def waveOutOpen(self, handle, dev, fmt, cb, instance, flags):
        assert dev == WAVE_MAPPER and cb == instance == flags == 0
        f = c.cast(fmt, c.POINTER(WaveFormat)).contents
        self.format = (f.wFormatTag, f.nChannels, f.nSamplesPerSec,
                       f.nAvgBytesPerSec, f.nBlockAlign, f.wBitsPerSample,
                       f.cbSize)
        rc = self.result("open")
        if not rc:
            c.cast(handle, c.POINTER(c.c_void_p))[0] = 654
        return rc

    def waveOutGetDevCapsW(self, handle, caps, size):
        assert handle == 654 and size == c.sizeof(WaveInCaps)
        return self.result("caps")

    def waveOutPrepareHeader(self, handle, ptr, size):
        header = c.cast(ptr, c.POINTER(WaveHeader)).contents
        assert not header.dwFlags
        rc = self.result("prepare")
        if not rc:
            header.dwFlags = 2
            self.headers.append(header)
        return rc

    def waveOutWrite(self, handle, ptr, size):
        header = c.cast(ptr, c.POINTER(WaveHeader)).contents
        rc = self.result("write")
        if not rc:
            data = c.string_at(header.lpData, header.dwBufferLength)
            self.written.append((c.addressof(header), data))
        return rc

    def mark_done(self, address):
        for header in self.headers:
            if c.addressof(header) == address:
                header.dwFlags = 2 | WHDR_DONE
                return
        raise AssertionError("no such buffer")

    def waveOutReset(self, handle):
        return self.result("reset")

    def waveOutUnprepareHeader(self, handle, ptr, size):
        header = c.cast(ptr, c.POINTER(WaveHeader)).contents
        header.dwFlags = 0
        return self.result("unprepare")

    def waveOutClose(self, handle):
        return self.result("close")


class WindowsSpeakerBackendTests(unittest.TestCase):
    def setUp(self):
        self.driver = SpeakerDriver()
        self.backend = WindowsSpeakerBackend(api=self.driver)

    def tearDown(self):
        if not self.backend.dead and self.backend.handle.value:
            self.backend.close()

    def test_start_opens_48k_mono_and_prepares_the_pool(self):
        self.backend.start()
        self.assertEqual(self.driver.format, (1, 1, 48000, 96000, 2, 16, 0))
        self.assertEqual(len(self.driver.headers), SPEAKER_BUFFER_COUNT)
        self.assertTrue(self.backend.running)

    def test_write_splits_into_device_pieces(self):
        self.backend.start()
        payload = bytes(range(256)) * 100  # 25600 bytes -> 3 pieces
        self.backend.write(payload)
        pieces = [data for _addr, data in self.driver.written]
        self.assertEqual(len(pieces), 3)
        self.assertTrue(all(len(p) == SPEAKER_BUFFER_SAMPLES * 2
                            for p in pieces))
        joined = b"".join(pieces)
        self.assertEqual(joined[:len(payload)], payload)
        self.assertEqual(set(joined[len(payload):]), {0})  # zeroed tail

    def test_pool_exhaustion_drops_instead_of_blocking(self):
        self.backend.start()
        for buffer in self.backend.buffers:
            buffer.written = True  # occupied and not DONE
        self.backend.write(b"\x01" * FRAME_BYTES)
        self.assertEqual(self.backend.dropped_pieces, 1)
        self.assertEqual(self.driver.written, [])

    def test_done_buffer_is_reused(self):
        self.backend.start()
        self.backend.write(b"\x01" * FRAME_BYTES)
        address = self.driver.written[0][0]
        self.driver.mark_done(address)
        self.backend.write(b"\x02" * FRAME_BYTES)
        self.assertEqual(len(self.driver.written), 2)
        self.assertEqual(self.driver.written[1][0], address)
        self.assertEqual(self.backend.dropped_pieces, 0)

    def test_odd_chunk_fails_closed(self):
        self.backend.start()
        with self.assertRaises(PartyAudioUnavailable):
            self.backend.write(b"\x01\x02\x03")

    def test_write_without_start_raises(self):
        with self.assertRaises(PartyAudioUnavailable):
            self.backend.write(b"\x00" * FRAME_BYTES)

    def test_close_failure_kills_the_backend(self):
        self.backend.start()
        self.driver.fail["close"] = 33
        with self.assertRaises(PartyAudioUnavailable):
            self.backend.close()
        self.assertTrue(self.backend.dead)
        with self.assertRaises(PartyAudioUnavailable):
            self.backend.start()

    def test_non_windows_default_backend_refuses(self):
        with patch("pcpsparty.party_audio.sys.platform", "linux"):
            with self.assertRaises(PartyAudioUnavailable):
                WindowsSpeakerBackend()


if __name__ == "__main__":
    unittest.main()