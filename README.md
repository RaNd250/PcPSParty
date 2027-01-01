# SquadDock

An independent open-source Windows companion for PlayStation parties. SquadDock is not affiliated with or endorsed by Sony Interactive Entertainment.

## Windows beta

**SquadDock.Windows.exe** is the single supported Windows application (C# / WinUI 3). The former Python/Tk prototype is retired and removed from the active source tree and build pipelines. Do not launch an old `SquadDock.exe` offline-prototype shortcut.

**Current public download: 2027.1.7.0 Beta 1**, unsigned Windows x64 prerelease. This branch prepares 2027.1.8.0 with Program Files installation and opt-in post-install launch; that draft is not yet a public release.

| Download | How to use |
| --- | --- |
| [**Beta 1 Windows installer (.exe)**](https://github.com/RaNd250/SquadDock/releases/download/v2027.1.7.0-beta.1/SquadDock-2027.1.7.0-Windows-x64-UNSIGNED-BETA-Setup.exe) | Run setup for your Windows user account (Beta 1 installs per-user). |
| [**Beta 1 portable ZIP**](https://github.com/RaNd250/SquadDock/releases/download/v2027.1.7.0-beta.1/SquadDock-2027.1.7.0-Windows-x64-UNSIGNED-BETA.zip) | Extract the complete ZIP and launch `SquadDock.Windows.exe`. |

[Release notes](https://github.com/RaNd250/SquadDock/releases/tag/v2027.1.7.0-beta.1) · [SHA-256 checksums](https://github.com/RaNd250/SquadDock/releases/download/v2027.1.7.0-beta.1/SHA256SUMS.txt) · [Exact Beta 1 source](https://github.com/RaNd250/SquadDock/tree/5a285a43e240c51cec92e1cf864549d2c22697fb) · [Beta 1 CI](https://github.com/RaNd250/SquadDock/actions/runs/53190617968)

A checksum verifies file integrity, not publisher identity. The next draft machine-wide installer requests administrator elevation only for setup; it targets native x64 Program Files. Open **SquadDock (Windows)** from the Start Menu normally. A selected post-install launch proceeds only with a verified unelevated token; silent setup never launches. Existing per-user data and unrelated old shortcuts remain untouched.

Project site: [squadock.cc](https://squadock.cc/). See [Windows installer instructions](docs/windows-installer.md), [changelog](CHANGELOG.md), [privacy](docs/privacy.md) and [roadmap](docs/roadmap.md).

## Current capabilities and limits

- Existing native PSN code-approval flow, friends and invitations, party creation/join/leave, voice playback and explicitly enabled microphone, local audio devices and volume.
- Responsive Account & Login, Party & Friends and Settings; app-owned overlay, tray controls and local history. Avatar/profile details appear only if the existing bridge supplies valid provider data, otherwise initials or truthful fallback.
- User confirmed live login, sent and received invitations and party voice in version 2027.1.5.0. Subsequent builds require their own acceptance tests; automated CI does not sign in to a real account or send invitations.
- The native bridge lacks individual mixed-stream peer volume/mute, shared room naming, direct/group text and voice messaging, and supported persistent-session renewal. No fake controls or undocumented integration are presented as working. Session material stays in memory. See [WinUI architecture and capability boundaries](docs/csharp-port.md).
- Optional recording is local-only, starts only after explicit participant-consent confirmation, with a visible indicator and stop control; recording policy and limits are in [Privacy](docs/privacy.md).

## Source and build

The Windows application is in [windows/SquadDock.sln](windows/SquadDock.sln). The application and installer derive version metadata from the canonical project version. Use the reviewed [.NET/WinUI Windows CI workflow](.github/workflows/windows-csharp-ci.yml), which restores dependencies, builds and tests the actual executable, verifies the immutable native-bundle pin, checks runtime resource integrity and exercises the installer on a disposable Windows runner. The [native bridge](native/chiaki-party/) has its own pinned-source Windows/Linux offline tests; native synthetic audio probes are not a second client.

The project is AGPL-3.0-or-later; see [LICENSE](LICENSE). Previous MIT-licensed material retains [its notice](LICENSES/MIT.txt). [Third-party notices and corresponding source](THIRD_PARTY_NOTICES.md) identify chiaki-ng-core and the exact native libraries, build recipes and source archives, Microsoft application/runtime packages and NAudio. The bundle carries actual license texts and provenance. The historical prototype remains in repository history for attribution/source availability, not the current build.

## Release and security

The unsigned beta is not a trusted signed updater package or a production signing release. See [code-signing policy](docs/code-signing-policy.md) and [updater](docs/windows-updater.md). Signing, installer trust and release authorization are separate fail-closed gates. Never commit or share credentials, account/session material, proprietary PlayStation files, intercepted traffic or private logs.

Use [GitHub issues](https://github.com/RaNd250/SquadDock/issues) for sanitized reports; do not include private account data or tokens.
