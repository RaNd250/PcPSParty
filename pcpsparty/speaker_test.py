"""Explicit finite local speaker test, generated PCM only, no microphone."""
import io
import math
import struct
import wave


def tone_pcm():
    rate, duration = 16000, 0.25
    samples = int(rate * duration)
    frames = bytearray()
    for i in range(samples):
        envelope = min(1.0, i / 160, (samples - 1 - i) / 160)
        frames += struct.pack("<h", int(3000 * envelope * math.sin(2 * math.pi * 440 * i / rate)))
    output = io.BytesIO()
    with wave.open(output, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(rate)
        w.writeframes(frames)
    return output.getvalue()


def play_test_tone(player=None):
    """Call only from an explicit user gesture; synchronous, 250 ms maximum audio."""
    if player is None:
        import winsound
        player = lambda pcm: winsound.PlaySound(pcm, winsound.SND_MEMORY | winsound.SND_NODEFAULT)
    player(tone_pcm())
