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
