# SquadDock isolated peer transport QA

This research executable tests a restricted derivative of the generic pinned
Chiaki peer provider with an official, unmodified libdatachannel build. It is
not a party client, does not expose a reusable service connection interface, and
is never included in the installed app. There is no PSN/login, external
signaling, real microphone, external peer, or account/session handling.

## Build provenance and safeguards

- [chiaki-ng-core](https://github.com/chiaki-ng/chiaki-ng-core/tree/d15662dce2b301b822911422d3f6dec84da98232)
  pin `d15662dce2b301b822911422d3f6dec84da98232`, AGPL-3.0-or-later.
- Official [libdatachannel 0.25.0](https://github.com/paullouisageneau/libdatachannel/tree/af4d275e6a61ba3da7ed83dec8d2edb63f51a2bc),
  exact pin `af4d275e6a61ba3da7ed83dec8d2edb63f51a2bc`, MPL-2.0.
  Its required public submodule gitlinks are:
  - [libjuice](https://github.com/paullouisageneau/libjuice/tree/9924b454794e00237192c799b7d07d9c7b00af2e):
    `9924b454794e00237192c799b7d07d9c7b00af2e`, MPL-2.0.
  - [libsrtp](https://github.com/cisco/libsrtp/tree/d33b8ffb1491a0b4b58a206889f09800cf7310ab):
    `d33b8ffb1491a0b4b58a206889f09800cf7310ab`, BSD-style license (retain exact LICENSE).
  - [usrsctp](https://github.com/paullouisageneau/usrsctp/tree/6a768c4618ca2442cfda21064075f84ff94c1863):
    `6a768c4618ca2442cfda21064075f84ff94c1863`, BSD-style license (retain exact LICENSE.md).
  - [plog](https://github.com/SergiusTheBest/plog/tree/94899e0b926ac1b0f4750bfbd495167b4a6ae9ef):
    `94899e0b926ac1b0f4750bfbd495167b4a6ae9ef`, MIT.
  The examples-only JSON submodule is not initialized or built.
- Local vetted OpenSSL 3.0.22 and Opus 1.3.1 were used. Preserve OpenSSL,
  [Opus notices](https://opus-codec.org/license/), runtime licenses and the exact
  corresponding source/build instructions before distributing any combined work.

The pinned Chiaki provider normally requires a nonstandard libdatachannel
compatibility option for legacy SHA-1 DTLS signatures. This experiment
intentionally **does not support it**: the build-time transform verifies the
exact original provider source SHA-256, rejects that profile flag and any ICE
server, and binds libjuice to IPv4 loopback. The upstream checkout is not
modified; the disposable generated derivative is compiled only into the QA
executable. No security compatibility patch, external account or service
protocol is reproduced here.

The executable checks the current OS network namespace before creating peers and
refuses any non-loopback interface. Its only negotiation is between two local
objects, held in memory; candidate addresses must be local host candidates. It
runs a fixed binary message and generated Opus samples, verifies exact received
bytes and decoder sample counts, then closes both peers. No input arguments for
remote data, no playback, and no credentials. It deliberately refuses to run on
the ordinary host network. The transport is standard DTLS-SRTP/SCTP using official
libdatachannel, not evidence that a proprietary party service works.

## Reproduce the local build

Use trusted clean Git checkouts at the exact pins above. Explicitly initialize
only `deps/plog deps/usrsctp deps/libjuice deps/libsrtp` in the upstream
libdatachannel checkout, after checking the upstream gitlinks and their URLs.
Build them in the same compiler/standard-library environment, no examples,
tests, WebSockets, or runtime service calls:

```sh
cmake -S "$LDC_SRC" -B "$LDC_BUILD" -G Ninja \
  -DCMAKE_C_COMPILER=clang-19 -DCMAKE_CXX_COMPILER=clang++-19 \
  -DCMAKE_CXX_FLAGS=-stdlib=libc++ -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_POSITION_INDEPENDENT_CODE=ON -DBUILD_SHARED_LIBS=OFF \
  -DBUILD_SHARED_DEPS_LIBS=OFF -DUSE_GNUTLS=OFF -DUSE_MBEDTLS=OFF \
  -DUSE_NICE=OFF -DPREFER_SYSTEM_LIB=OFF -DNO_WEBSOCKET=ON \
  -DNO_MEDIA=OFF -DNO_EXAMPLES=ON -DNO_TESTS=ON
cmake --build "$LDC_BUILD" --target datachannel --parallel 3
```

Record hashes of the four static archives from that known local build
(`libdatachannel.a`, `deps/libjuice/libjuice.a`,
`deps/libsrtp/libsrtp2.a`, `deps/usrsctp/usrsctplib/libusrsctp.a`). These are
integrity checks, not signatures. Then configure only the narrow QA target;
the CMake project checks the source pins and supplied dependency digests:

```sh
cmake -S native/chiaki-peer-offline -B build/native-peer -G Ninja \
  -DCMAKE_CXX_COMPILER=clang++-19 -DCMAKE_CXX_FLAGS=-stdlib=libc++ \
  -DCMAKE_BUILD_TYPE=Release \
  -DCHIAKI_CORE_SRC="$CHIAKI_CORE_SRC" -DLDC_SRC="$LDC_SRC" -DLDC_BUILD="$LDC_BUILD" \
  -DSD_DATACHANNEL_SHA256="$TRUSTED_DATACHANNEL_HASH" \
  -DSD_JUICE_SHA256="$TRUSTED_JUICE_HASH" -DSD_SRTP_SHA256="$TRUSTED_SRTP_HASH" \
  -DSD_SCTP_SHA256="$TRUSTED_SCTP_HASH"
cmake --build build/native-peer --parallel 2
```

Run it only inside a temporary isolated network namespace. The `ip` command
changes only the new namespace's loopback interface; it never changes the
host's interfaces.

```sh
unshare --net -- sh -c 'ip link set lo up && exec timeout 35s "$1"' sh \
  "$(realpath build/native-peer/synthetic_loopback_peer)"
```

The transport execution is Linux-only because it requires the OS network-namespace gate.
A normal host invocation should refuse, before peer creation. The Windows QA
workflow compiles and links the pinned provider against official pinned dependencies
and runs an unconditional refusal executable only; no peer creation or sockets
are permitted. Windows builds pinned Opus v1.5.2 and [official OpenSSL 3.0.22](https://github.com/openssl/openssl/tree/a279090b9cd6b682a5a178410765a63e619fa2d9)
(Apache-2.0) from source in runner temp, since the runner lacks development
headers. The OpenSSL static build has no tests or assembly acceleration;
its TLS protocols and signature policy are unchanged.
A verified equivalent isolation mechanism is required for Windows transport tests. The upstream provider
also emits a deprecation warning for its RTP body accessor under libdatachannel
0.25.0; use a reviewed size-aware accessor and malformed-packet tests before
ever considering less-constrained transport. No full upstream build,
production integration, live voice, or redistribution is established by this
probe.
