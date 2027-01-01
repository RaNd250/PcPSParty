# Squadock

An independent open-source Windows companion for PlayStation parties. Squadock is not affiliated with or endorsed by Sony Interactive Entertainment.

## Windows beta

**Squadock** is the single supported Windows client (C# / WinUI 3). The next build uses `Squadock.Windows.exe`, matching the project brand and folder spelling. Existing published Beta 3 retains its original two-d executable and setup names. The former Python/Tk prototype is retired and removed from the active source tree and build pipelines. Do not launch an old `SquadDock.exe` offline-prototype shortcut.

**Current public download: 2027.1.9.0 Beta 3**, unsigned Windows x64 prerelease. Includes machine-wide Program Files installation and the **Launch SquadDock** checkbox on the final setup page.

| Download | How to use |
| --- | --- |
| [**Beta 3 Windows installer (.exe)**](https://github.com/RaNd250/squadock/releases/download/v2027.1.9.0-beta.3/SquadDock-2027.1.9.0-Windows-x64-UNSIGNED-BETA-Setup.exe) | Run setup normally; accept UAC to install into native x64 Program Files. Leave Launch SquadDock checked to open the app on Finish, or clear it to finish without launch. |
| [**Beta 3 portable ZIP**](https://github.com/RaNd250/squadock/releases/download/v2027.1.9.0-beta.3/SquadDock-2027.1.9.0-Windows-x64-UNSIGNED-BETA.zip) | Extract the complete ZIP and launch `SquadDock.Windows.exe`. |

[Release notes](https://github.com/RaNd250/squadock/releases/tag/v2027.1.9.0-beta.3) · [SHA-256 checksums](https://github.com/RaNd250/squadock/releases/download/v2027.1.9.0-beta.3/SHA256SUMS.txt) · [Exact Beta 3 source](https://github.com/RaNd250/squadock/tree/b31d011c0f6ef374d9d7714e21c9fb8f27069c81) · [Beta 3 CI](https://github.com/RaNd250/squadock/actions/runs/53206790828)

A checksum verifies file integrity, not publisher identity. The repository has been renamed; Beta 3 checks the canonical endpoint directly. Builds through 2027.1.8.0 may report an update-check error because the old GitHub endpoint redirects. Download manually using the links above. The Beta 3 machine-wide installer requests administrator elevation only for setup; it targets native x64 Program Files. Open **SquadDock (Windows)** from the Start Menu normally. A selected post-install launch proceeds only with a verified unelevated token; silent setup never launches. Existing per-user data and unrelated old shortcuts remain untouched. All 273 managed tests, Windows CI and an upgrade on a physical Windows PC passed. Signed automatic installation and current live PSN/audio-device validation remain pending. [Previous beta releases](https://github.com/RaNd250/squadock/releases).

Project site: [squadock.cc](https://squadock.cc/). See [Windows installer instructions](docs/windows-installer.md), [changelog](CHANGELOG.md), [privacy](docs/privacy.md) and [roadmap](docs/roadmap.md).

## Current capabilities and limits

- Existing native PSN code-approval flow, friends and invitations, party creation/join/leave, voice playback and explicitly enabled microphone, local audio devices and volume.
- Responsive Account & Login, Party & Friends and Settings; app-owned overlay, tray controls and local history. Avatar/profile details appear only if the existing bridge supplies valid provider data, otherwise initials or truthful fallback.
- User confirmed live login, sent and received invitations and party voice in version 2027.1.5.0. Subsequent builds require their own acceptance tests; automated CI does not sign in to a real account or send invitations.
- Beta 3 lacks individual mixed-stream peer volume/mute, shared room naming, direct/group text and voice messaging, and supported persistent-session renewal. The next build adds foreground existing PSN direct/group **text** conversations with explicit send; it does not infer a voice-party-to-text mapping, start new conversations, offer direct voice calls, or promise per-user volume/mute. No fake controls or undocumented integration are presented as working. Session material stays in memory. See [WinUI architecture and capability boundaries](docs/csharp-port.md).
- Optional recording is local-only, starts only after explicit participant-consent confirmation, with a visible indicator and stop control; recording policy and limits are in [Privacy](docs/privacy.md).

## Source and build

The Windows application is in [windows/SquadDock.sln](windows/SquadDock.sln). The application and installer derive version metadata from the canonical project version. Use the reviewed [.NET/WinUI Windows CI workflow](.github/workflows/windows-csharp-ci.yml), which restores dependencies, builds and tests the actual executable, verifies the immutable native-bundle pin, checks runtime resource integrity and exercises the installer on a disposable Windows runner. The [native bridge](native/chiaki-party/) has its own pinned-source Windows/Linux offline tests; native synthetic audio probes are not a second client.

The project is AGPL-3.0-or-later; see [LICENSE](LICENSE). Previous MIT-licensed material retains [its notice](LICENSES/MIT.txt). [Third-party notices and corresponding source](THIRD_PARTY_NOTICES.md) identify chiaki-ng-core and the exact native libraries, build recipes and source archives, Microsoft application/runtime packages and NAudio. The bundle carries actual license texts and provenance. The historical prototype remains in repository history for attribution/source availability, not the current build.

## Release and security

The unsigned beta is not a trusted signed updater package or a production signing release. See [code-signing policy](docs/code-signing-policy.md) and [updater](docs/windows-updater.md). Signing, installer trust and release authorization are separate fail-closed gates. Never commit or share credentials, account/session material, proprietary PlayStation files, intercepted traffic or private logs.

Use [GitHub issues](https://github.com/RaNd250/squadock/issues) for sanitized reports; do not include private account data or tokens.
