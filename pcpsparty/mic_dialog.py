"""A visible, opt-in and time-limited local microphone diagnostic."""
import time
import tkinter as tk
from tkinter import ttk

from .mic_meter import MicCleanupError, MicUnavailable, WindowsMicMeter

TEST_SECONDS = 30
NO_DATA_SECONDS = 3
POLL_MS = 50
STOPPED = "Microphone off. Click Start to begin a local level test."


class MicDiagnosticWindow:
    def __init__(self, root, *, factory=WindowsMicMeter, supported=True,
                 can_start=lambda: True, on_close=lambda: None,
                 fatal=lambda: None, now=time.monotonic):
        self.factory, self.supported = factory, supported
        self.can_start, self.on_close, self.fatal, self.now = can_start, on_close, fatal, now
        self.backend = self.timer = None
        self.closed = False
        self.started_at = self.last_data_at = 0.0
        self.window = tk.Toplevel(root)
        self.window.title("Local microphone test only")
        self.window.transient(root)
        self.window.resizable(False, False)
        self.window.protocol("WM_DELETE_WINDOW", self.close)
        self.window.bind("<Unmap>", self._unmap, add="+")
        frame = ttk.Frame(self.window, padding=16)
        frame.grid(sticky="nsew")
        ttk.Label(frame, text="Local microphone test only",
                  font=("TkDefaultFont", 12, "bold")).grid(row=0, column=0, columnspan=2, sticky="w")
        ttk.Label(frame, text="Start explicitly to see the Windows input level for up to 30 seconds. "
                  "No recording to files, playback or transmission. Not connected to a party.",
                  wraplength=420).grid(row=1, column=0, columnspan=2, sticky="w", pady=6)
        self.device = tk.StringVar(value="Input device: not opened")
        ttk.Label(frame, textvariable=self.device, wraplength=420).grid(
            row=2, column=0, columnspan=2, sticky="w", pady=4)
        self.level = tk.DoubleVar(value=0.0)
        ttk.Progressbar(frame, maximum=100, variable=self.level, length=420).grid(
            row=3, column=0, columnspan=2, pady=4, sticky="ew")
        self.status = tk.StringVar(value=STOPPED)
        ttk.Label(frame, textvariable=self.status, wraplength=420).grid(
            row=4, column=0, columnspan=2, sticky="w", pady=6)
        self.start_button = ttk.Button(frame, text="Start local test", command=self.start)
        self.start_button.grid(row=5, column=0, sticky="ew", padx=(0, 4))
        self.stop_button = ttk.Button(frame, text="Stop / mute input", command=self.stop)
        self.stop_button.grid(row=5, column=1, sticky="ew", padx=(4, 0))
        self.update_mute()

    def _buttons(self):
        allow = self.supported and self.can_start()
        self.start_button.configure(state="normal" if allow and self.backend is None else "disabled")
        self.stop_button.configure(state="normal" if self.backend is not None else "disabled")

    def update_mute(self):
        if self.closed:
            return
        if not self.supported:
            self.status.set("Local microphone test is available on Windows only.")
        elif not self.can_start():
            if not self.stop("Microphone off (muted). Unmute, then click Start if desired."):
                return
        elif self.backend is None and self.status.get().startswith("Microphone off (muted)"):
            self.status.set(STOPPED)
        self._buttons()

    def start(self):
        if self.closed or self.backend is not None or not self.supported or not self.can_start():
            return
        try:
            self.backend = self.factory()
            name = self.backend.start()
            self.device.set(f"Input device: {name}")
            self.level.set(0)
            self.status.set("MICROPHONE ON — local level only. Waiting for input…")
            self.started_at = self.last_data_at = self.now()
            self._buttons()
            self.timer = self.window.after(POLL_MS, self._poll)
        except MicCleanupError:
            self._unsafe_close()
        except (MicUnavailable, OSError, RuntimeError) as exc:
            self.stop(str(exc) or "Microphone unavailable.")
        except Exception:
            self.stop("Microphone test failed. Input closed.")

    def _poll(self):
        self.timer = None
        if self.closed or self.backend is None:
            return
        if not self.can_start():
            self.stop("Microphone off (muted).")
            return
        now = self.now()
        if now - self.started_at >= TEST_SECONDS:
            self.stop("Microphone off (30-second test ended).")
            return
        try:
            peak = self.backend.read_peak()
            if peak is None:
                if now - self.last_data_at >= NO_DATA_SECONDS:
                    self.stop("No microphone data received. Input closed.")
                    return
            else:
                self.last_data_at = now
                self.level.set(100 * min(1.0, max(0.0, peak)))
                remaining = max(0, int(TEST_SECONDS - (now - self.started_at)))
                self.status.set(f"MICROPHONE ON — local level only ({remaining}s left).")
            self.timer = self.window.after(POLL_MS, self._poll)
        except Exception:
            self.stop("Microphone test failed. Input closed.")

    def _unsafe_close(self):
        # The backend retains any driver-owned memory until process exit.
        # Exit the whole app instead of hiding a possibly open microphone.
        self.backend = None
        self.fatal()

    def stop(self, message=STOPPED):
        if self.timer is not None:
            self.window.after_cancel(self.timer)
            self.timer = None
        backend, self.backend = self.backend, None
        if backend is not None:
            try:
                backend.close()
            except Exception:
                self._unsafe_close()
                return False
        self.level.set(0)
        self.device.set("Input device: not opened")
        self.status.set(message)
        self._buttons()
        return True

    def _unmap(self, event):
        if event.widget is self.window and not self.closed:
            self.stop("Microphone off (window hidden).")

    def close(self):
        if self.closed:
            return
        self.closed = True
        stopped = self.stop()
        if stopped:
            self.window.destroy()
        self.on_close()
