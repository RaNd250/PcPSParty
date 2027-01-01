# SquadDock

**PlayStation party voice on Windows.** SquadDock (formerly PcPSParty) is an independent, open-source desktop companion for PlayStation parties. It brings friends, invitations, party voice, local audio controls and an overlay together in a lightweight C# / WinUI 3 application. No Android emulator or Python installation is required for the Windows client.

SquadDock is unofficial, not affiliated with or endorsed by Sony Interactive Entertainment, and does not imply official PlayStation SDK access or service approval.

## Windows client status

| Version | Status |
| --- | --- |
| **2027.1.5.0** | User live-tested: PSN sign-in through the approval page, creating a party, sending an invitation, a friend joining and talking, receiving an invitation, joining that party and talking. This is a user test, not an automated PSN service test. |
| **2027.1.6.0** | Unsigned Windows x64 QA build. CI passed. Updated responsive Party & Friends layout, party playback after explicit entry, whole-party volume, mic controls, overlay and local action history. Live device and party validation of this exact build remains pending. |
| **2027.1.7.0** | Public unsigned beta pending final validation, packaging and distribution-license checks. Account UI improvements, confirmed right-click friend invitations, consent-gated local incoming-party voice recording (not microphone recording) and updater work are being prepared, with a portable ZIP and Windows installer planned. Not available yet. |

## Try the Windows QA build

[Download 2027.1.6.0 Windows x64 unsigned QA](https://github.com/RaNd250/SquadDock/actions/runs/53179613821/artifacts/18416794520)

Extract the complete download and launch `SquadDock.Windows.exe`. This is a test build, not a signed production release. The GitHub Actions artifact may require a GitHub login and expires January 8, 2027, at 18:22 UTC. [Exact QA source revision](https://github.com/RaNd250/SquadDock/tree/95ac818ed112aa43145d1a55a7c51262f1c787e4).

Maintainer-verified QA download SHA-256: `227270d16ffb15f359b75be1ffc437d65e03fd906c471ce4ff228ba717408fc4`.

The native bridge-backed client is under active development in [draft PR #23](https://github.com/RaNd250/SquadDock/pull/23). The **main branch contains project documentation only**. See the [draft source](https://github.com/RaNd250/SquadDock/tree/1dfff5616fd1356c76d1a734ecc061b3e8b5f8fd) and [changelog](https://github.com/RaNd250/SquadDock/blob/1dfff5616fd1356c76d1a734ecc061b3e8b5f8fd/CHANGELOG.md).

## Roadmap and privacy

Direct text/voice messages, per-person mute/volume, party kick, session persistence and other unsupported bridge features are not available. Discord room links / Rich Presence are roadmap items only; a voice relay would require supported service interfaces and participant consent. No Discord integration or Xbox-console release is available. See the [roadmap](https://github.com/RaNd250/SquadDock/blob/1dfff5616fd1356c76d1a734ecc061b3e8b5f8fd/docs/roadmap.md).

Microphone use is explicit. Account sessions remain in memory; no password is entered into SquadDock. [QA privacy information](https://github.com/RaNd250/SquadDock/blob/95ac818ed112aa43145d1a55a7c51262f1c787e4/docs/privacy.md) and [code-signing policy](https://github.com/RaNd250/SquadDock/blob/1dfff5616fd1356c76d1a734ecc061b3e8b5f8fd/docs/code-signing-policy.md). SignPath application and signing are planned, not approved; no signed release exists. Use [GitHub Issues](https://github.com/RaNd250/SquadDock/issues) for feedback. Do not post passwords, approval codes, or account/session information.

## License and credits

SquadDock's original work uses **AGPL-3.0-or-later** ([LICENSE](LICENSE)). Previously distributed MIT bootstrap material retains its existing permissions and copyright notice ([historical MIT notice](LICENSES/MIT.txt)). Dependencies retain their original licenses; the project license does not relicense upstream code.

Thanks to [Chiaki-ng](https://github.com/chiaki-ng/chiaki-ng), [Chiaki-ng-core](https://github.com/chiaki-ng/chiaki-ng-core) and other upstream contributors. See the [historical provenance](THIRD_PARTY_NOTICES.md) and [exact 1.6 QA third-party/runtime notices and corresponding source](https://github.com/RaNd250/SquadDock/blob/95ac818ed112aa43145d1a55a7c51262f1c787e4/THIRD_PARTY_NOTICES.md). No proprietary PlayStation APK, artwork or credentials are distributed.
