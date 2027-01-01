# SquadDock native party bridge

AGPL-3.0-or-later. Targeted integration against chiaki-ng-core pin
`cfbb8b2f98717cd20aa5af44c2c8930889b4021c`. This is research code, not a
Sony-sanctioned integration and not a shipped feature. The GUI does not use
it yet; do not enable it from the GUI until the project's release gate is
satisfied.

## What is here

- `squadbridge.h` — the supported interface: a stable C ABI
  (`sb_open`, `sb_sign_in_npsso`, `sb_join`, `sb_send_microphone`,
  `sb_status_json`, ...). Int16 PCM at 48 kHz in, JSON status out. All
  state is in-memory; nothing is written to disk and no credential outlives
  `sb_close`.
- `squadbridge.cpp` / `bridge_internal.hpp` — the implementation: a
  `Bridge` class that owns the in-memory stores, the chiaki-ng-core
  wiring (`ChiakiNg`), the signed-in `PsUser` and a `PartyAdapter` visit.
  A mutex serializes calls; status and playback callbacks fire on bridge
  threads and must not re-enter the bridge. Sign-in takes an NPSSO value
  (never a Sony password) and generates a random non-secret device id.
- `party_adapter.hpp` — the caller-owned adapter from the compile-only
  phase (PR #12), extended with `join(party_id, bridge_only)`, `in_party()`
  and `mic_enabled()`. The microphone stays muted until the host explicitly
  enables it; the bridge never captures audio itself.
- `test_compile.cpp` — compile-only signature checks against the pinned
  public headers (no link, no runtime).
- `test_bridge.cpp` — offline runtime tests: pure JSON helpers, C ABI null
  safety, and the sign-in failure path against an injected HTTP provider
  that refuses every request. No network, no credentials, no audio devices.

## Building the linkable library

Requires CMake >= 3.24, a C++23 toolchain that satisfies chiaki-ng-core
(GCC 16+ or Clang 17+ with a stdlib providing floating-point
`std::from_chars` and `<format>`), Opus development files, and a clean
checkout of the pinned core.

```sh
git clone https://github.com/chiaki-ng/chiaki-ng-core core
git -C core checkout cfbb8b2f98717cd20aa5af44c2c8930889b4021c
cmake -S native/chiaki-party -B build -DCHIAKI_CORE_SRC=core \
  -DSQUADDOCK_BUILD_BRIDGE=ON
cmake --build build --target squaddock_party_bridge squaddock_bridge_test
ctest --test-dir build
```

`SQUADDOCK_ALLOW_DIRTY_CORE=ON` exists for local scratch builds against a
modified core checkout; CI and release builds must never use it. The pin
itself is always enforced.

The library target `squaddock_party_bridge` links `libchiaking`,
`libchiaking_chiaki_ng` and `libchiaking_media_opus` from the pinned core.
`squaddock_party_bridge_shared` builds the same code as a shared library
(`.so`/`.dylib`/`.dll`) for the Python `ctypes` binding in
`pcpsparty/squadbridge.py`; the GUI party section loads it automatically
from a build directory, from `$SQUADBRIDGE_LIBRARY`, or stays disabled.
The shared build configures the core with position-independent code.

## Runtime status (verified recipe, 2026-12-31)

`sb_open` needs chiaki-ng-core's stock platform: a curl build with WebSocket
support (`CURL_VERSION_WS`, curl 8.13+) and OpenSSL 3.x. `PartyVoice`
additionally requires the platform to supply **peer_connection + websocket +
http**: peer connections come from libdatachannel (with chiaki's
SHA1-DTLS-signature patch), websocket/http from curl, and Opus via
pkg-config. Distributions that ship older curl (Ubuntu 24.04, Debian 12)
build without the HTTP backend; `sb_open` then returns NULL with an
explanatory message and the offline tests cover exactly that path.

Verified working on the build VM (Debian 12, clang-19 + libc++-19 against
the scratch-patched core for the libc++ float `from_chars` gap — see
`SQUADDOCK_ALLOW_DIRTY_CORE`):

- curl 8.24.0 from source (`./configure --prefix=/opt/curl-ws
  --with-openssl`; needs `libpsl-dev`) → `sb_open` succeeds.
- CMake 4.5.2 binary tarball: the system CMake 3.25's FindCURL does not
  know the `WS`/`WSS` components the core requests, so with an older CMake
  the backend stays off even when a new curl is installed.
- libjuice 1.7.4 and libdatachannel 0.24.6 (the versions chiaki-ng-swift
  pins), both with the project-local patches from that repository's
  `lib/patches/`, installed under `/opt/dc-deps`. They MUST be built with
  the same stdlib as the core (clang-19 + libc++ here): a libstdc++-built
  libdatachannel exports `std::` mangling that does not link against the
  core's `std::__1::` references.
- Result: `party_available()` is true, and signed-out `join`/`leave`/
  `enable_microphone` are refused fail-closed without network. The live
  session driver is `pcpsparty/party_qa.py` (silence up, party playback
  down to a WAV file); it needs a fresh NPSSO and a real party id, nothing
  else. Point the GUI or the harness at the build with
  `$SQUADBRIDGE_LIBRARY` and `LD_LIBRARY_PATH=/opt/curl-ws/lib:/opt/dc-deps/lib`.

Direct RUDP peer links still need the OpenSSL >= 3.2 secure-datagram binding
(the build VM has 3.0.x); `bridge_only` joins work through PlayStation's
relays without it.

CI: `party-bridge-linux.yml` builds and runs the offline tests on Ubuntu
24.04 (LLVM 21 + libc++-21, no curl backend). `party-bridge-windows-full.yml`
builds on MSYS2 mingw64 — chiaki-ng's own supported Windows toolchain; the
pinned core does NOT compile under MSVC (C3493 lambda capture in
`authorised_request.cpp`, C3867 on `error.kind` in `diagnostics/trace.hpp`)
and upstream never builds with MSVC. `party-bridge-windows.yml` keeps the
compile-only check.

## Known limits

- No microphone capture: the host feeds PCM frames of exactly 960 samples.
- No party list or discovery: the host supplies the party id.
- No persistence: every run signs in again.
- Direct peer links (RUDP) need the OpenSSL 3.2+ secure-datagram binding;
  `bridge_only` joins work through PlayStation's relays without it.
- Status JSON keys are stable but the format may still change before P2.
## Text conversations (optional managed consumer, release-gated)

The same pinned core includes its public `Messages` service with existing
PSN text conversations, thread pages and text send. The additive C ABI
exports `sb_conversations_json`, `sb_messages_thread_json`,
`sb_send_text_json` and `sb_messages_cancel`. No new sign-in, service
scope, or direct HTTP endpoint is introduced.

- The signed-in account selects a returned group/thread pair; voice party
  session IDs are not message group/thread IDs. The service does not create
  new conversations. A direct conversation is not a one-to-one voice call.
- Calls run on a worker; one operation at a time; the bridge requests
  cancellation after 20 seconds, and sign-out/account replacement cancels
  and waits. Do not close the native handle with a call outstanding.
- Upstream validates text (512 UTF-16 code units); a failed or cancelled
  send has uncertain delivery, so do not automatically replay it.
- A non-text item is represented as unsupported, not interpreted or fetched.
  The UI must not log/store personal messages, sender IDs, group/thread IDs,
  or response bodies. No automatic read receipts; no new chats, background
  polling, or platform-wide block/report capability is implied.
- The API is part of an independent open-source client, not evidence of
  Sony permission. Keep the feature gated until the product's authorized
  integration and safety validation is complete. Offline fixtures do not
  contact PlayStation or prove live account permissions.

Public API reference:
https://github.com/chiaki-ng/chiaki-ng-core/blob/cfbb8b2f98717cd20aa5af44c2c8930889b4021c/include/libchiaking/messages.hpp
