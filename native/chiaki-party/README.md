# SquadDock native party bridge

AGPL-3.0-or-later. Targeted integration against chiaki-ng-core pin
`d15662dce2b301b822911422d3f6dec84da98232`. This is research code, not a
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
git -C core checkout d15662dce2b301b822911422d3f6dec84da98232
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

## Runtime status (P1: linkable, not live)

`sb_open` needs chiaki-ng-core's stock platform, which needs a curl build
with WebSocket support (`CURL_VERSION_WS`, curl 8.13+) and OpenSSL 3.x.
Distributions that ship older curl (Ubuntu 24.04, Debian 12) build without
the HTTP backend; `sb_open` then returns NULL with an explanatory message
and the offline tests cover exactly that path. Live party QA (a later
phase) needs a host with a suitable curl, or the Windows/vcpkg stack.

The Linux CI workflow (`party-bridge-linux.yml`) builds the bridge and runs
the offline tests on Ubuntu 24.04 with clang and libstdc++-13; the
Windows workflow (`party-bridge-windows.yml`) keeps the compile-only check.

## Known limits

- No microphone capture: the host feeds PCM frames of exactly 960 samples.
- No party list or discovery: the host supplies the party id.
- No persistence: every run signs in again.
- Direct peer links (RUDP) need the OpenSSL 3.2+ secure-datagram binding;
  `bridge_only` joins work through PlayStation's relays without it.
- Status JSON keys are stable but the format may still change before P2.