# Local microphone diagnostic (draft)

This is a user-triggered input-level test, not voice chat. It is separate from
the Party model, synthetic native codec adapter and the closed live-integration
gate. There is no audio output path, no PSN or other network transport, and no
audio file or history.

The Windows-only ctypes binding loads the system WinMM DLL only when the visible
test's Start button is activated. It selects a compatible recording input via
WAVE_MAPPER, shows the actual device product name reported by the driver (Windows
may truncate this label to 31 UTF-16 code units), and uses 48 kHz mono 16-bit PCM.
Four 40 ms buffers are allocated in memory; the UI polls completed blocks for
a scalar peak from 0 to 1 and erases each block before returning it to WinMM.
The meter is relative signal amplitude, not a calibrated SPL or a verified voice
quality score.

Stop is synchronous: cancel the UI timer, stop and reset the driver, release
prepared buffers and close the handle. Failure before start cleans up the
partial session. A close failure exits the application, never leaves an
apparently stopped session hidden in the tray, and retains ownership of any
driver-referenced memory until process exit. The app does not open or restart
input after a room change, unmute, reconnect or restoration from tray. The
session ends automatically after 30 seconds; three seconds without an audio
block is a device-data timeout, not an indication of silence. The stop button,
app mute, dialog close/minimize, main close/minimize/hide, room changes and
exit also end the session.

Windows system microphone privacy controls and device access restrictions remain
in force. The app does not modify them or require administrator access. Driver
compatibility and actual hardware level response still require an explicit
manual test on an authorized Windows machine. WinMM is the minimal compatibility
API chosen for this temporary level test; Microsoft recommends WASAPI for new
production audio applications, which remains a separate future milestone.

Primary API documentation:
- [waveInOpen](https://learn.microsoft.com/en-us/windows/win32/api/mmeapi/nf-mmeapi-waveinopen)
- [waveInGetDevCapsW](https://learn.microsoft.com/en-us/windows/win32/api/mmeapi/nf-mmeapi-waveingetdevcapsw)
- [Waveform input](https://learn.microsoft.com/en-us/windows/win32/multimedia/managing-waveform-audio-recording)
- [Audio data blocks](https://learn.microsoft.com/en-us/windows/win32/multimedia/audio-data-blocks)
- [waveInReset](https://learn.microsoft.com/en-us/windows/win32/api/mmeapi/nf-mmeapi-waveinreset)
- [waveInUnprepareHeader](https://learn.microsoft.com/en-us/windows/win32/api/mmeapi/nf-mmeapi-waveinunprepareheader)

Tests inject synthetic driver data and fake meter UI levels. No CI or automatic
smoke test opens a real microphone. Test results are not evidence of physical
audio access, echo cancellation, transmission, playback or live party chat.
