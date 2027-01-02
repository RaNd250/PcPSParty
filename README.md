# Squadock

## PC. PlayStation. One party.

**Cross-platform party chat for PC & PS5.**

Talk with your PlayStation friends from your PC using an independent, open-source desktop companion for PlayStation parties. A public Windows beta is available; a macOS Apple Silicon development beta/preview is in progress. Squadock connects to PlayStation parties, not cross-platform gameplay, and is not affiliated with or endorsed by Sony Interactive Entertainment.

## Platforms

| Platform | Status |
| --- | --- |
| Windows x64 | [Public Beta 6](https://github.com/RaNd250/squadock/releases/tag/v2027.1.12.0-beta.6) — installer and portable ZIP available below. |
| macOS 15+ (Apple Silicon / ARM64) | [Development beta/preview](https://github.com/RaNd250/squadock/pull/33) — CI-tested foundation; not a public download or live PSN client yet. |

## macOS (development beta/preview)

The Apple Silicon port is being developed in [draft PR #33](https://github.com/RaNd250/squadock/pull/33), using the shared managed core and a responsive Avalonia desktop UI. The [verified ARM64 CI run](https://github.com/RaNd250/squadock/actions/runs/53241888909) passed 309 managed tests, native offline tests and relocatable app-bundle diagnostics, including synthetic Keychain and CoreAudio checks. The development bundle uses ad-hoc signing; it is not a distributed, notarized beta.

Live PSN login, invitations, conversations and party voice are not enabled or verified in this macOS preview. Secure transport integration, physical Mac QA, license review, Developer ID signing and notarization are still pending. Follow the draft PR for development progress; no macOS installer or download is published at this time.

## Windows beta

**Squadock** is the single supported Windows client (C# / WinUI 3). The current executable is `Squadock.Windows.exe`, matching the project brand and folder spelling. [Previous Beta 3](https://github.com/RaNd250/squadock/releases/tag/v2027.1.9.0-beta.3) retains its original two-d executable and setup names. The former Python/Tk prototype is retired and removed from the active source tree and build pipelines. Do not launch an old `SquadDock.exe` offline-prototype shortcut.

**Current public download: 2027.1.12.0 Beta 6**, unsigned Windows x64 prerelease. Includes grouped/direct messages with bounded in-memory chat history, automatic foreground refresh, separate current voice-party controls, optional support and optional Launch with Windows. Startup release notifications remain read-only by default and can be disabled in Settings.

| Download | How to use |
| --- | --- |
| [**Beta 6 Windows installer (.exe)**](https://github.com/RaNd250/squadock/releases/download/v2027.1.12.0-beta.6/Squadock-2027.1.12.0-Windows-x64-UNSIGNED-BETA-Setup.exe) | Run setup normally; accept UAC to install into native x64 Program Files. Leave Launch Squadock checked to open the app on Finish, or clear it. The separate Launch Squadock with Windows choice is off by default. |
| [**Beta 6 portable ZIP**](https://github.com/RaNd250/squadock/releases/download/v2027.1.12.0-beta.6/Squadock-2027.1.12.0-Windows-x64-UNSIGNED-BETA.zip) | Extract the complete ZIP and launch `Squadock.Windows.exe`. |

[Release notes](https://github.com/RaNd250/squadock/releases/tag/v2027.1.12.0-beta.6) · [SHA-256 checksums](https://github.com/RaNd250/squadock/releases/download/v2027.1.12.0-beta.6/SHA256SUMS.txt) · [Exact Beta 6 source](https://github.com/RaNd250/squadock/tree/ea80bb837e629e55a2168966254ae961c9cca5b3) · [Beta 6 CI](https://github.com/RaNd250/squadock/actions/runs/53314533575)

A checksum verifies file integrity, not publisher identity. Builds through 2027.1.8.0 may report an update-check error because the old GitHub endpoint redirects; download manually using the links above. Beta 6 requests administrator elevation only for machine-wide setup, installs to `C:\Program Files\Squadock` and migrates a verified registered previous `SquadDock` install; it preserves unrelated files and user-local data. Open **Squadock (Windows)** from the Start Menu normally. A selected post-install launch or Windows startup registration requires a verified unelevated original-user token; silent setup never launches or enables startup registration. All 342 managed tests, full Windows/native CI and disposable-runner installer/upgrade tests passed for Beta 6. The checked startup option invoked the exact installed registration helper and elevated/unverified context was safely refused; interactive standard-user positive registration and live Beta 6 PSN/audio/controller acceptance remain pending. A newer release notice opens only its official GitHub release page when clicked. Automatic asset download or installation is disabled until release signing and installer trust are configured. [Previous Beta 5](https://github.com/RaNd250/squadock/releases/tag/v2027.1.11.0-beta.5) · [Beta 5 source](https://github.com/RaNd250/squadock/tree/c865f9513eef6a691e92af8d51eed65a96a7ac02) · [Beta 5 CI](https://github.com/RaNd250/squadock/actions/runs/53306483135) · [Previous Beta 4](https://github.com/RaNd250/squadock/releases/tag/v2027.1.10.0-beta.4) · [Beta 4 source](https://github.com/RaNd250/squadock/tree/896202549d9a2454b6ec8399af78bd896ea86095) · [Beta 4 CI](https://github.com/RaNd250/squadock/actions/runs/53216575318) · [All previous beta releases](https://github.com/RaNd250/squadock/releases).

Project site: [squadock.cc](https://squadock.cc/). See [Windows installer instructions](docs/windows-installer.md), [changelog](CHANGELOG.md), [privacy](docs/privacy.md) and [roadmap](docs/roadmap.md).

## Optional support

Squadock is free and open source. If you find it useful, you can optionally [support its development on Buy Me a Coffee](https://buymeacoffee.com/squadock). Donations are not required to use any feature.

## Windows beta capabilities and limits

- Existing native PSN code-approval flow, friends and invitations, party creation/join/leave, voice playback and explicitly enabled microphone, local audio devices and volume.
- Responsive Account & Login, Party & Friends, Settings and Conversation; app-owned overlay, tray controls and local history. Avatar/profile details appear only if the existing bridge supplies valid provider data, otherwise initials or truthful fallback.
- User confirmed live login, sent and received invitations and party voice in version 2027.1.5.0. Subsequent builds require their own acceptance tests; automated CI does not sign in to a real account or send invitations.
- Existing PSN direct/group **text** conversations with explicit send were reported working by the user before Beta 6. Beta 6 introduces the grouped sidebar, bounded account-scoped memory cache and visible-view automatic read refresh; synthetic verification passed, but live Beta 6 acceptance remains pending. It lacks individual mixed-stream peer volume/mute, shared room naming, direct voice messaging and supported persistent-session renewal; it does not infer a voice-party-to-text mapping, start new conversations, offer direct voice calls, or promise per-user volume/mute. No fake controls or undocumented integration are presented as working. Session material stays in memory. See [WinUI architecture and capability boundaries](docs/csharp-port.md).
- Optional recording is local-only, starts only after explicit participant-consent confirmation, with a visible indicator and stop control; recording policy and limits are in [Privacy](docs/privacy.md).

## Source and build

The Windows application is in [windows/SquadDock.sln](windows/SquadDock.sln). The application and installer derive version metadata from the canonical project version. Use the reviewed [.NET/WinUI Windows CI workflow](.github/workflows/windows-csharp-ci.yml), which restores dependencies, builds and tests the actual executable, verifies the immutable native-bundle pin, checks runtime resource integrity and exercises the installer on a disposable Windows runner. The [native bridge](native/chiaki-party/) has its own pinned-source Windows/Linux offline tests; native synthetic audio probes are not a second client.

The project is AGPL-3.0-or-later; see [LICENSE](LICENSE). Previous MIT-licensed material retains [its notice](LICENSES/MIT.txt). [Third-party notices and corresponding source](THIRD_PARTY_NOTICES.md) identify chiaki-ng-core and the exact native libraries, build recipes and source archives, Microsoft application/runtime packages and NAudio. The bundle carries actual license texts and provenance. The historical prototype remains in repository history for attribution/source availability, not the current build.

## Release and security

The unsigned beta is not a trusted signed updater package or a production signing release. See [code-signing policy](docs/code-signing-policy.md) and [updater](docs/windows-updater.md). Signing, installer trust and release authorization are separate fail-closed gates. Never commit or share credentials, account/session material, proprietary PlayStation files, intercepted traffic or private logs.

Use [GitHub issues](https://github.com/RaNd250/squadock/issues) for sanitized reports; do not include private account data or tokens.
