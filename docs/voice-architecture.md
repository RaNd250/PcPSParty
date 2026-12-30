# Independent voice architecture (research)

The target is a Windows desktop client with open mic, optional push-to-talk,
mute and an independently authored overlay. A local demo is not evidence that
PlayStation Network party connectivity is available.

## Separate media from service authorization

| Layer | Independent implementation | Status |
| --- | --- | --- |
| Windows capture/playback | Explicit device selection, Windows audio API; local test only | Not implemented |
| Voice processing | Voice activity, echo cancellation, noise suppression, gain, mute/PTT | Simulated controls only |
| Encoding | Standards-based Opus; optional separate proof-of-concept | Draft, synthetic PCM only |
| Transport | Standards-based WebRTC, local loopback peer tests | Not implemented |
| Party/session provider | Authorized identity, party membership, signaling and service-issued permissions | Not available |
| UI / overlay | Original desktop UI and controller controls | Offline prototype |

The Wave/Opus path should not presume the vendor's exact codec settings,
session protocol or network endpoints. WebRTC supplies media primitives, not
a proprietary service's party membership or signaling. Keep the provider
adapter disconnected unless the service grants the required permissions.

## Suggested acceptance sequence

1. Synthetic PCM → encoded packets → reconstructed PCM, with bounded buffers
   and packet-loss tests.
2. Opt-in Windows microphone/playback on the local machine; release device
   handles when leaving, explicit visible mic state, safe-device disconnect
   behavior, and no recording to disk by default.
3. Two local test peers with generated audio over loopback, verifying mute,
   PTT, disconnect and reconnect. No external servers or live service.
4. Controller and overlay display actual local voice state (never confuse
   genuine audio with simulation).
5. Only after service authorization is verified, use documented interfaces
   with a registered app identity and service-approved scope. Keep manual
   review gates for live authentication and voice transport.

## Standards and licensing

- [WebRTC peer connections](https://webrtc.org/getting-started/peer-connections)
- [WebRTC audio codec and processing requirements, RFC 7874](https://www.rfc-editor.org/info/rfc7874/)
- [Opus, RFC 6716](https://www.rfc-editor.org/info/rfc6716/)
- [RTP payload format for Opus, RFC 7587](https://www.rfc-editor.org/info/rfc7587/)

Use independently authored code and properly licensed public dependencies.
Record pinned versions, notices and redistribution terms before including
runtime libraries in an installer. Do not copy vendor binaries, code,
credentials, session tokens or private protocol details into the project.
The project's MIT license applies to original contributions only.
