# Squadock macOS port
Status: technical foundation, **not an installable or live PSN client**. Windows Beta 4 is untouched.

The .NET 8 core under `windows/src/SquadDock.Core` is reused. The pinned chiaki-ng-core has a Darwin backend; CI checks ARM64 compilation, the native test suite, shared library loading and required C ABI exports. The first job excludes HTTP/WebSocket and WebRTC transport, uses no credentials, and never opens a PSN session or microphone.

## Next milestones
1. Package pinned bridge with supported transport providers (curl WebSocket, OpenSSL, libdatachannel and compatible dependencies). Test dylib dependencies, ABI, security and license notices on Mac.
2. Build the macOS UI (Avalonia, pinned OSS release), matching the responsive Windows design. Reuse shared account, friends, party, invitations and conversation models. Keep any unsupported action disabled, not simulated.
3. Replace Windows-specific adapters with CoreAudio input/output (microphone permission and mute safety), Keychain-scoped storage, menu bar, overlay and controller APIs.
4. Test an authorized account from a physical Mac: login, profile and avatars, existing text conversations and explicit send/receive, party join/invite and two-way audio. Keep privacy permissions explicit and credentials out of logs.
5. Produce versioned private QA .app/DMG, then Developer ID signing, hardened runtime, notarization, dependency notices and updater gates before publication. Add Intel x64 only after ARM64 passes.

The first native run exposed floating-point std::from_chars availability in Apple's system libc++. CI explicitly links the actual Homebrew LLVM 21 bundled libc++ and libunwind, validates numeric parsing before building, and verifies the dylib loads. This runner-specific dependency is not a distributable runtime; bundling and compatibility need separate review.

Native CI uses free standard GitHub-hosted runners for this public repository. The native dylib is not published as a standalone release.

## Desktop development frontend
The arm64 Avalonia desktop project references the existing Core project, and builds an unsigned development .app on CI. It uses real shared offline view-model state for Account & Login, Party & Friends, Conversation and Settings. All network-dependent controls remain disabled until live transport, Keychain and CoreAudio are implemented. The CI `--self-test` verifies shared offline control gates; physical UI rendering, permissions and live interoperability remain unverified. No release artifact is published at this stage.

## Keychain platform adapter
The isolated macOS adapter implements the shared ITokenStore using Apple's Security framework SecItem APIs, scoped to the app's non-synchronizing generic-password item. No token plaintext file, command-line token, log or fallback is created. CI exercises only synthetic data in a disposable Keychain: absent, save, reload, update, and clear. The live composition root remains disabled until authentication and actual signed-Mac permissions are validated. See Apple's [Keychain items](https://developer.apple.com/documentation/security/keychain-items).

## CoreAudio device adapter
Default-device Audio Queue Services adapters use 48 kHz mono signed PCM, 20 ms frames, bounded native buffering and explicit microphone permission via AVFoundation. Microphone starts only with user consent and a live party, and the shared CaptureGate closes on stop. Speaker mute discards queued audio; unmute is explicit. CI validates dylib architecture, synthetic PCM ring wraparound and overflow without opening any audio hardware. The app does not wire these adapters into live UI yet; physical Mac testing, permission/signed entitlements, default-device changes and audio quality are outstanding. [Audio Queue Services](https://developer.apple.com/documentation/audiotoolbox/audio-queue-services), [macOS media permission](https://developer.apple.com/documentation/bundleresources/requesting-authorization-for-media-capture-on-macos).

## HTTP/WebSocket native milestone
CI now explicitly enables the upstream standard curl HTTP/HTTPS/WS/WSS backend and checks actual supported protocols, native linkage, offline tests and ABI. It still makes no PSN requests or logs in. The pinned upstream peer-provider CMake probe requires a specially modified libdatachannel configuration with legacy DTLS signature compatibility; the macOS port leaves WebRTC disabled rather than relaxing cryptographic safeguards. A supported secure peer transport is a separate compatibility requirement; text and voice must not be labeled live until verified with an authorized account/device. Homebrew linkage is for CI only and must be replaced with relocatable, licensed bundled runtime dependencies before distribution.

## Relocatable development bundle
The CI relocation tool recursively discovers the actual arm64 native dependencies from Mach-O load commands, copies only exact build/Homebrew inputs, rejects ambiguous/missing imports, rewrites non-system references to sibling paths, removes build rpaths, ad-hoc signs modified dylibs for local development and verifies the closure after moving the .app. The manifest includes per-library source/relocated SHA-256 and package license-evidence gaps. This is not Developer ID signing or notarization, actual PSN interoperability, or legal release clearance. No artifact is published.

## Integrated local diagnostics and QA gate
Settings includes a genuine local diagnostic check of native bridge and platform adapter exports plus synthetic PCM buffers. It never uses network, microphone, Keychain items or account/session information. The integrated moved .app CI includes 19 (subject to dependency versions) relocated native libraries and both platform adapters; builds and verifies a local ad-hoc signature, then runs the same diagnostic entry point. Missing libraries fail visibly, not as simulated connectivity.

Before a release, a physical Apple Silicon Mac with authorized test account and a supported secure party transport is required. Validate launch/resizing, account approval and sign-out, real avatars and existing direct/group text (explicit send), invite/join/leave, two-way voice, microphone permission denied/allowed, mute/unmute and device changes, and sign-out/leave stopping capture. Confirm Keychain persistence/clear on the actual signed app; test consent and private logs. Then review all dependency notices, add audio-input entitlement while preserving runtime protections, Developer ID sign/notarize, and verify on a clean Mac. Nothing published from this development CI.

The integrated macOS CI signs a native self-contained .NET single-file apphost (managed PE DLLs embedded, native dylibs remain siblings). This avoids the Apple bundle signing error for loose managed DLLs in Contents/MacOS while retaining strict nested-code verification. See [Microsoft .NET single-file deployment](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/) and [Apple code signing tasks](https://developer.apple.com/library/archive/documentation/Security/Conceptual/CodeSigningGuide/Procedures/Procedures.html).
