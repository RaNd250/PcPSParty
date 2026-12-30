# SquadDock native audio research adapter

This optional, offline-only build links selected pure audio components from
[chiaki-ng-core](https://github.com/chiaki-ng/chiaki-ng-core) into an independently
authored C ABI for synthetic QA. It is intentionally **not** linked to the desktop
UI, installer, account browser or any PSN/session/peer implementation. It does
not open a microphone or playback device, join a party, use credentials, or
make network requests.

## Source and dependency boundary

- Upstream pinned revision:
  [d15662dce2b301b822911422d3f6dec84da98232](https://github.com/chiaki-ng/chiaki-ng-core/tree/d15662dce2b301b822911422d3f6dec84da98232).
  The build requires its exact, clean Git checkout. It never downloads sources.
- Exactly four upstream translation units are compiled:
  `src/core/party/model/audio_level.cpp`,
  `src/core/media/adapters/voice_encoder.cpp`,
  `src/core/media/adapters/audio_decoder.cpp`, and
  `src/core/media/adapters/audio_output_layout.cpp`.
  Upstream headers are included directly. No upstream source or binary is copied
  into this repository.
- The Opus library is supplied explicitly by the build environment. Linux uses
  an installed Opus >= 1.3.1 via pkg-config. Windows accepts only the known static
  `opus.lib` and headers from an explicit prefix with an expected SHA-256 from
  that vetted build. For the Windows QA use the verified upstream
  [Opus 1.5.2 commit](https://github.com/xiph/opus/tree/ddbe48383984d56acd9e1ab6a090c54ca6b735a6)
  and build it separately without programs/tests; no fetch during this adapter build.
- The new native target does not compile Chiaki core session, account, signaling,
  WebRTC, peer-routing, or live transport providers. The full upstream core
  currently has independent Windows/Linux compiler blockers. This smaller target
  is not evidence that the full party client can be built or used.
- Upstream is unofficial. Open source licensing is not authorization to access
  Sony services. Real sign-in, membership, invites and peer signaling remain
  separate features requiring a legitimate, approved integration.

## Build and test

On a compatible C++23 Linux build host (Clang 19 with libc++ verified):

```sh
cmake -S native/chiaki-offline -B build/native-audio -G Ninja \
  -DCHIAKI_CORE_SRC=/absolute/path/to/clean-pinned-core \
  -DCMAKE_CXX_COMPILER=clang++-19 -DCMAKE_CXX_FLAGS=-stdlib=libc++ \
  -DCMAKE_BUILD_TYPE=Release
cmake --build build/native-audio --parallel 2
ctest --test-dir build/native-audio --output-on-failure --verbose --no-tests=error
python3 -B -m unittest discover -s native/chiaki-offline -p 'test_probe.py'
```

A separate Windows build recipe uses Visual Studio 2022 and the reviewed
pinned static Opus output. It has not yet been executed for this narrow adapter:

```powershell
cmake -S native/chiaki-offline -B build/native-audio -G "Visual Studio 17 2022" -A x64 `
  -DCHIAKI_CORE_SRC="C:/path/to/clean-pinned-core" `
  -DOPUS_ROOT="C:/path/to/vetted-static-opus-prefix" `
  -DOPUS_EXPECTED_SHA256="TRUSTED_BUILD_SHA256"
cmake --build build/native-audio --config Release --parallel 3
ctest --test-dir build/native-audio -C Release --output-on-failure --verbose --no-tests=error
```

The Python QA loader never auto-searches for libraries. Supply the absolute path
and known SHA-256 from your trusted local build (this confirms bytes but is
not authenticity signing):

```sh
python3 -B native/chiaki-offline/probe.py \
  --library /absolute/path/to/libsquaddock_chiaki_audio.so \
  --sha256 TRUSTED_BUILD_SHA256
```

The Windows output, if successfully built, is `squaddock_chiaki_audio.dll`;
specify its own trusted digest and absolute path. No DLL or SO is currently
included with the installed application.

## Native boundary and test scope

The adapter exports ABI version, Opus version, and one generated-signal probe.
Its only input is the required ABI identifier and output structure size.
It rejects invalid ABI/size/null output, generates mathematical samples
internally, encodes and decodes fifty frames, tests a concealed frame and
silence/voice-level classification, and returns bounded metrics only. There is
no incoming captured audio or output playback, packet wire format or endpoint,
account/session/token interface. The loader validates the ABI and metrics and
reports `psn_connected=false`, `peer_transport=false`, `microphone_open=false`.

## License and next milestones

The adapter is AGPL-3.0-or-later; its corresponding upstream code is also
AGPL-3.0-or-later. Keep upstream attribution and license notices and comply with
corresponding source and all dependency redistribution obligations before
distributing a combined library. The [upstream license](https://github.com/chiaki-ng/chiaki-ng-core/blob/d15662dce2b301b822911422d3f6dec84da98232/LICENSE)
and [Opus license](https://opus-codec.org/license/) are part of the provenance.
No upstream-specific app-store permissions are presumed to extend to SquadDock.

Next steps: run this narrow adapter in a standard Windows QA runner, then
design a separately opt-in local capture/playback path (with clear mute/device
loss behavior). A future WebRTC provider must be reviewed independently,
pinned, compatible, and tested exclusively against local synthetic peers
before considering any service integration. No peer providers are loaded here.
