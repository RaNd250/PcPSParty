# Local Opus frame proof of concept

This separate prototype is a codec-only exercise. It does not import from the
GUI, controller module, or account subsystem. It does not open audio devices,
store audio recordings, connect to the network, authenticate, or implement a
PlayStation Network party transport.

The adapter wraps the separately installed **libopus** C API with the standard
Python ctypes library. The fixed format for this experiment is 48 kHz mono,
signed 16-bit little-endian PCM, 20 ms per frame (960 samples / 1,920 bytes).
Encoded packets are bounded to 1,275 bytes; a receiver checks the declared
decoded sample count before decode. An explicit missing packet (`None`) asks
the decoder for one 20 ms packet-loss concealment frame; empty/oversized
packets and other frame durations are rejected. Opus is lossy, so exact sample
equality with the input is not a valid quality test. This is not a judgment of
speech quality or end-to-end voice latency.

Source code and binary of libopus are **not included**. Provide an explicit,
absolute path to a trusted installed runtime (do not use downloaded unknown
DLLs). No native library is loaded on module import. On Windows the explicit
load uses only its own library directory and System32 for dependent DLL
search, not the current directory or PATH. Windows native loading is planned
but has not been exercised by the Linux build-host smoke test. Verify the
exact runtime provenance and license before any future distribution.

## Offline tests

Always run validation and existing app tests:

```sh
python3 -m unittest discover -s tests -v
```

To additionally run the native smoke suite on a Linux host with a trusted
installed library, supply its verified local absolute path:

```sh
PCPSPARTY_TEST_OPUS_LIBRARY=/usr/lib/x86_64-linux-gnu/libopus.so.0 \
  python3 -m unittest discover -s tests -v
```

The example path is distribution-specific; it is not downloaded or assumed in
the app. Without this explicit setting, native tests skip and the standard
validation tests still run. A Windows test follows the same principle using
the environment variable and an independently trusted Windows Opus DLL.

Tests exercise fixed packet/PCM bounds, no implicit native load from a relative
path, several encode/decode frames using deterministic bounded synthetic PCM,
one discarded frame with packet-loss concealment, recovery, malformed packet
rejection and native-state cleanup. The input fixture is neither speech nor
music, and no audio playback or file is produced.

Next independent milestones: Windows trusted-runtime test, audio devices and
explicit consent, jitter/reordering simulation and per-stream mixing with
bounded queues. Do not equate this local roundtrip with compatibility with
another voice protocol or a PSN implementation. See [voice architecture](voice-architecture.md)
and [login plan](psn-login-plan.md).

Official references: [Opus API documentation](https://www.opus-codec.org/docs/html_api/index.html)
and [Opus license](https://www.opus-codec.org/license/). The original wrapper is
MIT-licensed with this repository. Opus itself is BSD-3-Clause and the project
documents its patent licensing conditions. See the repository's third-party
notices; future runtime bundling requires its actual copyright/license files.
