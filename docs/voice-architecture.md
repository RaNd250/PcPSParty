# Future voice architecture (research only)

The current SquadDock implementation is an offline UI/state demonstration. Its simulated rooms do not open a microphone or transmit audio. A separate opt-in Windows microphone-level diagnostic exists for local QA only. This document proposes a separately testable desktop audio architecture, not a PlayStation Network protocol implementation.

## Proposed local pipeline

1. **Audio devices:** use Windows WASAPI capture/playback through a maintained library (miniaudio is a candidate). Keep device selection, hotplug/recovery, mute and visible capture status independent from transport. Request microphone access explicitly before any user recording.
2. **Audio processing:** evaluate WebRTC Audio Processing for acoustic echo cancellation (AEC), noise suppression (NS) and automatic gain control (AGC). Keep local voice activation, open mic and optional push-to-talk modes distinct. Treat no room, mute, device disconnect, and explicit stop as clear device-state transitions.
3. **Codec:** evaluate Opus, using 20 ms frames initially with appropriately selected sample rate, channels and bitrate. A receiver jitter buffer adapts to timing variance, while the supported codec's packet-loss concealment (PLC) handles gaps. Avoid assuming that a fixed codec, framing or payload format matches PSN.
4. **Playback:** mix per-user decoded audio locally with independent stream gain/mute, bounded queues and hotplug-safe output. Provide explicit feedback when no source is active.
5. **Transport boundary:** use an interface that accepts/produces opaque audio frames independently of device and codec logic. A fake local loopback transport permits reproducible QA with generated synthetic samples only; no real user microphone without consent. Do not design bespoke production cryptography. A future authorized Sony integration must separately establish compatible authentication, service transport, security and codec requirements using supported evidence before any live network interaction.

## Reference projects and standards

- [Opus license](https://www.opus-codec.org/license/) documents the codec's BSD-style copyright license and royalty-free patent licensing conditions. [Opus API documentation](https://opus-codec.org/docs/opus_api-1.6.pdf) describes decoder behavior for packet loss.
- [Discord voice connection documentation](https://docs.discord.com/developers/topics/voice-connections) specifies its own 48 kHz stereo Opus audio requirements. This is an example of a public voice service design, not evidence about PSN.
- [Mumble](https://www.mumble.info/about/) is an open-source BSD-licensed low-latency voice application. Its [audio settings documentation](https://www.mumble.info/documentation/user/audio-settings/) provides useful independent UX ideas. No Mumble code is incorporated.
- [WebRTC Audio Processing public interface](https://webrtc.googlesource.com/src/+/4366c5469fefb6a1e641378a2bb152e3c5ad7421/modules/audio_processing/include/audio_processing.h) is an evaluation reference, not an imported implementation. Check the actual component's license and bundled dependencies before integration.

## Test gates

- Synthetic audio encode/decode loopback, controlled packet loss and reordering, latency and resource measurement without external services.
- Device-loss/reconnect, mode switching, focus changes, PTT release, mute and explicit capture permission tests.
- Verify that no sample is captured, persisted or transmitted before consent and activation; retain no user voice in test fixtures.
- Document and validate runtime versions and all dependency licenses before distribution.
- No PSN compatibility claim until an authorized interface, security requirements and independent end-to-end testing establish it.

No codec, device library, service SDK or third-party implementation is bundled by this proposal.

## WebRTC media boundary and implementation sequence

Explicitly distinguish media transport from party/session authorization.
[WebRTC peer connections](https://webrtc.org/getting-started/peer-connections)
support audio and independent signaling; they do not grant proprietary service
membership. The [WebRTC audio requirements (RFC 7874)](https://www.rfc-editor.org/info/rfc7874/)
specify Opus support; [RFC 6716](https://www.rfc-editor.org/info/rfc6716/) and
[RFC 7587](https://www.rfc-editor.org/info/rfc7587/) describe the Opus codec and
RTP packetization. These standards are candidates for our local proof of concept,
not a claim about a vendor's exact codec, packet framing, endpoints or permissions.

| Layer | Status |
| --- | --- |
| Windows local level test | WinMM volatile input buffers only; fake-driver QA; no playback, codec wiring or transport |
| Voice processing, mute/PTT | Simulated controls only |
| Standards-based Opus wrapper | Separate draft, synthetic PCM only |
| WebRTC transport | Local test peers not implemented |
| Party/session provider | Authorized identity, membership and signaling not available |
| Desktop UI / overlay | Offline prototype |

Suggested order: validate synthetic codec tests, then explicit opt-in local
capture/playback and safe device loss; connect two test peers over loopback
using generated audio; verify real local indicators, mute, PTT and disconnect;
only then evaluate a documented, authorized service integration. No external
signaling or voice servers are needed for the initial local tests.

The AGPL-3.0-or-later chiaki-ng-core library is being evaluated separately for Windows feasibility. The provider remains disconnected; an offline build or test pass does not establish authorization to connect to PSN. The repository's previous MIT notice is retained, and any combined distribution must comply with upstream and dependency terms.
