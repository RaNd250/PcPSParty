"""Fake native driver tests; never load the Windows DLL or use a microphone."""
import ctypes as c
import unittest
from unittest.mock import patch

from pcpsparty.mic_meter import (
    BUFFER_COUNT, FRAMES, RATE, WHDR_DONE, WAVE_MAPPER, WaveFormat, WaveHeader,
    WaveInCaps, MicUnavailable, MicCleanupError, WindowsMicMeter, _failed_closes,
)


class Driver:
    def __init__(self):
        self.calls = []
        self.pending = {}
        self.fail = {}
        self.format = None
        self.during_add = []

    def result(self, name):
        self.calls.append(name)
        return self.fail.get(name, 0)

    def waveInOpen(self, handle, dev, fmt, cb, instance, flags):
        assert dev == WAVE_MAPPER and cb == instance == flags == 0
        f = c.cast(fmt, c.POINTER(WaveFormat)).contents
        self.format = (f.wFormatTag, f.nChannels, f.nSamplesPerSec,
                       f.nAvgBytesPerSec, f.nBlockAlign, f.wBitsPerSample, f.cbSize)
        rc = self.result("open")
        if not rc:
            c.cast(handle, c.POINTER(c.c_void_p))[0] = 123
        return rc

    def waveInGetDevCapsW(self, handle, caps, size):
        assert handle == 123 and size == c.sizeof(WaveInCaps)
        cap = c.cast(caps, c.POINTER(WaveInCaps)).contents
        for i, char in enumerate("Synthetic mic"):
            cap.szPname[i] = ord(char)
        return self.result("caps")

    def get_header(self, handle, ptr, size):
        assert handle.value == 123 and size == c.sizeof(WaveHeader)
        return c.cast(ptr, c.POINTER(WaveHeader)).contents

    def waveInPrepareHeader(self, handle, ptr, size):
        header = self.get_header(handle, ptr, size)
        assert not header.dwFlags
        rc = self.result("prepare")
        if not rc:
            header.dwFlags = 2
        return rc

    def waveInAddBuffer(self, handle, ptr, size):
        header = self.get_header(handle, ptr, size)
        assert header.dwFlags & 2
        self.during_add.append(max(abs(v) for v in (c.c_int16 * FRAMES).from_address(header.lpData)))
        rc = self.result("add")
        if not rc:
            header.dwFlags = 2 | 16
            self.pending[c.addressof(header)] = header
        return rc

    def waveInStart(self, handle):
        assert len(self.pending) == BUFFER_COUNT
        return self.result("start")

    def feed(self, values, nbytes=None):
        _, header = next(iter(self.pending.items()))
        self.pending.pop(c.addressof(header))
        samples = (c.c_int16 * FRAMES).from_address(header.lpData)
        for i, value in enumerate(values):
            samples[i] = value
        header.dwBytesRecorded = len(values) * 2 if nbytes is None else nbytes
        header.dwFlags = 2 | WHDR_DONE

    def waveInReset(self, handle):
        rc = self.result("reset")
        if not rc:
            for header in self.pending.values():
                header.dwFlags = 2 | WHDR_DONE
            self.pending.clear()
        return rc

    def waveInStop(self, handle):
        return self.result("stop")

    def waveInUnprepareHeader(self, handle, ptr, size):
        header = self.get_header(handle, ptr, size)
        if c.addressof(header) in self.pending:
            return 33
        header.dwFlags = 0
        return self.result("unprepare")

    def waveInClose(self, handle):
        return self.result("close") or (33 if self.pending else 0)


class NativeMeterTests(unittest.TestCase):
    def setUp(self):
        self.driver = Driver()
        self.meter = WindowsMicMeter(api=self.driver)

    def tearDown(self):
        if self.meter in _failed_closes:
            # Fake driver only, no Windows memory owner exists.
            _failed_closes.remove(self.meter)
        elif self.meter.active:
            self.meter.close()

    def test_structure_sizes_and_initial_state(self):
        self.assertEqual(c.sizeof(WaveFormat), 18)
        # Native WAVEINCAPSW / WAVEOUTCAPSW are 84 bytes (they end in
        # dwSupport); GetDevCapsW fills all of it regardless of cbSize.
        self.assertEqual(c.sizeof(WaveInCaps), 84)
        self.assertEqual(c.sizeof(WaveHeader), 48 if c.sizeof(c.c_void_p) == 8 else 32)
        self.assertFalse(self.meter.active)
        self.assertEqual(self.driver.calls, [])
        self.meter.close()
        self.assertEqual(self.driver.calls, [])

    def test_start_then_scalar_peak_and_erase(self):
        self.assertEqual(self.meter.start(), "Synthetic mic")
        self.assertEqual(self.driver.format, (1, 1, RATE, RATE*2, 2, 16, 0))
        self.assertTrue(self.meter.active)
        self.assertIsNone(self.meter.read_peak())
        self.driver.feed([0, -16_384, 120])
        self.assertEqual(self.meter.read_peak(), .5)
        self.assertEqual(self.driver.during_add, [0] * (BUFFER_COUNT + 1))
        self.driver.feed([-32_768])
        self.assertEqual(self.meter.read_peak(), 1.0)
        self.driver.feed([0, 0])
        self.assertEqual(self.meter.read_peak(), 0.0)

    def test_stop_resets_before_unpreparing_and_zeroes_all_buffers(self):
        self.meter.start()
        self.driver.feed([123, -456])
        held = list(self.meter.buffers)
        self.meter.close()
        self.assertEqual(self.driver.calls[-6:], ["reset"] + ["unprepare"] * BUFFER_COUNT + ["close"])
        self.assertTrue(all(not any(buffer.samples) for buffer in held))
        self.assertFalse(self.meter.active)
        self.assertFalse(self.meter.handle.value)
        self.assertEqual(self.meter.buffers, [])
        self.assertEqual(self.driver.pending, {})
        with self.assertRaises(MicUnavailable):
            self.meter.read_peak()
        previous = list(self.driver.calls)
        self.meter.close()
        self.assertEqual(self.driver.calls, previous)

    def test_bad_driver_size_fails_closed_instead_of_reading_oob(self):
        self.meter.start()
        self.driver.feed([], nbytes=FRAMES * 2 + 2)
        with self.assertRaises(MicUnavailable):
            self.meter.read_peak()
        self.meter.close()
        self.assertFalse(self.meter.active)

    def test_open_failure_does_not_close_a_null_handle_or_start(self):
        self.driver.fail["open"] = 4
        with self.assertRaises(MicUnavailable):
            self.meter.start()
        self.assertEqual(self.driver.calls, ["open"])

    def test_partial_start_failure_releases_prepared_buffer(self):
        self.driver.fail["add"] = 5
        with self.assertRaises(MicUnavailable):
            self.meter.start()
        self.assertEqual(self.driver.calls, ["open", "caps", "prepare", "add",
                                             "reset", "unprepare", "close"])
        self.assertFalse(self.meter.handle.value)
        self.assertFalse(self.meter.active)

    def test_cleanup_failure_retains_owned_memory_and_refuses_restart(self):
        self.meter.start()
        self.driver.fail["reset"] = 1
        self.driver.fail["close"] = 33
        with self.assertRaises(MicCleanupError):
            self.meter.close()
        self.assertIn("stop", self.driver.calls)
        self.assertIn(self.meter, _failed_closes)
        self.assertFalse(self.meter.active)
        self.assertEqual(len(self.meter.buffers), BUFFER_COUNT)
        with self.assertRaises(MicUnavailable):
            self.meter.start()
        with self.assertRaises(MicCleanupError):
            self.meter.close()

    def test_non_windows_default_backend_refuses_without_loading_api(self):
        with patch("pcpsparty.mic_meter.sys.platform", "linux"):
            with self.assertRaises(MicUnavailable):
                WindowsMicMeter()


if __name__ == "__main__":
    unittest.main()
