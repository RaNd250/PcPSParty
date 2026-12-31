"""CLI harness for live party-voice QA against the native squadbridge (research).

Send-path QA without microphone hardware: feeds 20 ms silence frames at real
time and records everything the bridge plays back into a WAV file, so a human
can verify whether party voice actually flows end to end. Requires the shared
bridge library built per native/chiaki-party/README.md and a host with curl
>= 8.13 (WebSocket) for ``sb_open`` to succeed; without them this harness
fails closed and says why.

The NPSSO is read once (hidden prompt, or ``--npsso-stdin`` for automation),
handed to the native bridge and never printed, logged or persisted.

Usage:
    python -m pcpsparty.party_qa --party-id 123456789 --seconds 30 \
        [--out party-qa.wav] [--library PATH] [--direct] [--npsso-stdin]

Exit codes: 0 success, 2 sign-in failed, 3 join failed, 4 microphone could
not be enabled, 5 bridge unavailable, 6 bad arguments/usage.
"""
from __future__ import annotations

import argparse
import getpass
import sys
import time
import wave
from pathlib import Path

from . import squadbridge

FRAME_SECONDS = squadbridge.SAMPLES_PER_FRAME / 48000.0  # 20 ms at 48 kHz


def _read_npsso(*, from_stdin: bool) -> str:
    if from_stdin:
        value = sys.stdin.readline()
    else:
        value = getpass.getpass("NPSSO (input hidden): ")
    value = value.strip()
    if not value:
        raise ValueError("empty NPSSO")
    return value


class _WavRecorder:
    """Playback-callback sink: writes int16 mono 48 kHz frames to a WAV file.

    Only the native playback thread writes; the main thread reads the size
    after :meth:`close`. Callbacks never re-enter the bridge.
    """

    def __init__(self, path: Path) -> None:
        self._wave = wave.open(str(path), "wb")
        self._wave.setnchannels(1)
        self._wave.setsampwidth(2)
        self._wave.setframerate(48000)
        self._bytes = 0

    def __call__(self, samples: bytes) -> None:
        if samples:
            self._wave.writeframes(samples)
            self._bytes += len(samples)

    @property
    def received_bytes(self) -> int:
        return self._bytes

    def close(self) -> None:
        self._wave.close()


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        prog="python -m pcpsparty.party_qa",
        description="Live party-voice QA: silence up, party playback down to WAV.")
    parser.add_argument("--party-id", required=True, help="PSN party id to join")
    parser.add_argument("--seconds", type=float, default=30.0,
                        help="send duration in seconds (default 30)")
    parser.add_argument("--out", default="party-qa.wav",
                        help="WAV file for received party audio (default party-qa.wav)")
    parser.add_argument("--library", default=None,
                        help="path to the shared squadbridge library")
    parser.add_argument("--direct", action="store_true",
                        help="allow direct RUDP peer links (needs OpenSSL >= 3.2); "
                             "default is bridge-only through PlayStation relays")
    parser.add_argument("--npsso-stdin", action="store_true",
                        help="read the NPSSO from stdin instead of a hidden prompt")
    args = parser.parse_args(argv)

    if args.seconds <= 0:
        parser.error("--seconds must be positive")

    recorder: _WavRecorder | None = None

    def playback(data: bytes) -> None:
        if recorder is not None:
            recorder(data)

    bridge, reason = squadbridge.load(args.library, on_status=None,
                                      on_playback=playback)
    if bridge is None:
        print(f"bridge unavailable: {reason}", file=sys.stderr)
        return 5

    try:
        recorder = _WavRecorder(Path(args.out))
    except OSError as exc:
        print(f"cannot open output WAV: {exc}", file=sys.stderr)
        bridge.close()
        return 6

    try:
        try:
            npsso = _read_npsso(from_stdin=args.npsso_stdin)
        except (ValueError, EOFError) as exc:
            print(f"NPSSO input rejected: {exc}", file=sys.stderr)
            return 6

        code = bridge.sign_in_npsso(npsso)
        del npsso
        if code != squadbridge.SB_OK:
            print(f"sign-in failed: {squadbridge.error_text(code)}", file=sys.stderr)
            return 2
        print("signed in")

        code = bridge.join(args.party_id, bridge_only=not args.direct)
        if code != squadbridge.SB_OK:
            print(f"join failed: {squadbridge.error_text(code)}", file=sys.stderr)
            return 3
        print(f"joined party {args.party_id} ({'direct' if args.direct else 'bridge-only'})")

        code = bridge.enable_microphone()
        if code != squadbridge.SB_OK:
            print(f"microphone enable failed: {squadbridge.error_text(code)}",
                  file=sys.stderr)
            return 4

        silence = squadbridge.silence_frame()
        deadline = time.monotonic() + args.seconds
        sent = 0
        next_tick = time.monotonic()
        last_status = 0.0
        while time.monotonic() < deadline:
            if bridge.send_microphone_frame(silence) != squadbridge.SB_OK:
                print("send failed; stopping", file=sys.stderr)
                break
            sent += 1
            now = time.monotonic()
            if now - last_status >= 1.0:
                status = bridge.status()
                print(squadbridge.format_status(status), flush=True)
                last_status = now
            next_tick += FRAME_SECONDS
            delay = next_tick - time.monotonic()
            if delay > 0:
                time.sleep(delay)
        print(f"sent {sent} frames ({sent * FRAME_SECONDS:.1f}s of silence)")

        bridge.mute()
        bridge.leave()
        # Let in-flight playback callbacks land before closing the bridge.
        time.sleep(0.3)
    except KeyboardInterrupt:
        print("interrupted", file=sys.stderr)
        try:
            bridge.mute()
            bridge.leave()
        except Exception:
            pass
        return 130
    finally:
        bridge.close()
        recorder.close()

    received_ms = recorder.received_bytes / 2 / 48000.0 * 1000.0
    print(f"received {received_ms:.0f} ms of party audio -> {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())