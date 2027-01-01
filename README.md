# SquadDock

**Stay in the party.**

An independent, open-source Windows client for PlayStation parties, voice chat and invitations. Friends, party voice, local audio controls and an overlay in a lightweight C# / WinUI 3 application. No Android emulator or Python installation is required.

[Website](https://squadock.cc/) · [Releases](https://github.com/RaNd250/SquadDock/releases) · [Report an issue](https://github.com/RaNd250/SquadDock/issues)

## Download for Windows

[**Windows x64 · 2027.1.6.0 unsigned QA build**](https://github.com/RaNd250/SquadDock/actions/runs/53179613821/artifacts/18416794520)

Extract the complete download, then launch `SquadDock.Windows.exe`. This is a test build, not a signed production release. The GitHub Actions artifact may require a GitHub login and expires January 8, 2027, at 18:22 UTC. [Exact QA source revision](https://github.com/RaNd250/SquadDock/tree/95ac818ed112aa43145d1a55a7c51262f1c787e4).

Maintainer-verified QA download SHA-256: `227270d16ffb15f359b75be1ffc437d65e03fd906c471ce4ff228ba717408fc4`.

**2027.1.7.0 public beta is pending.** A portable ZIP and Windows installer are planned after final validation, packaging and distribution-license checks. The Windows application beta will appear on [GitHub Releases](https://github.com/RaNd250/SquadDock/releases); the existing bridge bundle is not an application installer.

## What works

- **2027.1.5.0:** User live-tested PSN sign-in through the approval page, party creation, sending and receiving invitations, joining parties and two-way voice. This was a real user test, not an automated PSN service test.
- **2027.1.6.0 QA:** Responsive Party & Friends layout, whole-party volume, playback after explicit party entry, mic controls, overlay and local action history. CI passed; live validation of this exact build remains pending.
- **2027.1.7.0, in development:** Account UI improvements, confirmed right-click friend invitations, consent-gated local incoming-party voice WAV recording (not microphone recording), and updater work.

Direct text/voice messages, per-person mute/volume, party kick and session persistence are not available in the pinned bridge. Discord room links / Rich Presence are roadmap items only; a voice relay would require supported service interfaces and participant consent. No Discord integration or Xbox-console release is available. See the [roadmap](https://github.com/RaNd250/SquadDock/blob/1dfff5616fd1356c76d1a734ecc061b3e8b5f8fd/docs/roadmap.md).

## Source, privacy and signing

The Windows client is under active development in [draft PR #23](https://github.com/RaNd250/SquadDock/pull/23). The **main branch contains project documentation only** while implementation integration is pending. See the [draft source](https://github.com/RaNd250/SquadDock/tree/1dfff5616fd1356c76d1a734ecc061b3e8b5f8fd), [changelog](https://github.com/RaNd250/SquadDock/blob/1dfff5616fd1356c76d1a734ecc061b3e8b5f8fd/CHANGELOG.md) and [QA privacy information](https://github.com/RaNd250/SquadDock/blob/95ac818ed112aa43145d1a55a7c51262f1c787e4/docs/privacy.md).

Microphone use is explicit. Account sessions remain in memory; no password is entered into SquadDock. Do not post passwords, approval codes or account/session information. SignPath approval and signing are planned, not approved; no signed release exists. See the [code-signing policy](https://github.com/RaNd250/SquadDock/blob/1dfff5616fd1356c76d1a734ecc061b3e8b5f8fd/docs/code-signing-policy.md).

## License and credits

SquadDock's original work uses **AGPL-3.0-or-later** ([LICENSE](LICENSE)). Previously distributed MIT bootstrap material retains its existing permissions and copyright notice ([historical MIT notice](LICENSES/MIT.txt)). Dependencies retain their original licenses; the project license does not relicense upstream code.

Thanks to [Chiaki-ng](https://github.com/chiaki-ng/chiaki-ng), [Chiaki-ng-core](https://github.com/chiaki-ng/chiaki-ng-core) and other upstream contributors. See the [historical provenance](THIRD_PARTY_NOTICES.md) and [exact 1.6 QA third-party/runtime notices and corresponding source](https://github.com/RaNd250/SquadDock/blob/95ac818ed112aa43145d1a55a7c51262f1c787e4/THIRD_PARTY_NOTICES.md). No proprietary PlayStation APK, artwork or credentials are distributed.

SquadDock is unofficial, not affiliated with or endorsed by Sony Interactive Entertainment, and does not imply official PlayStation SDK access or service approval.
