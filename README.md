# SquadDock

**Stay in the party.**

An independent, open-source Windows client for PlayStation parties, voice chat and invitations. Friends, party voice, local audio controls and an overlay in a lightweight C# / WinUI 3 application. No Android emulator or Python installation is required.

[Website](https://squadock.cc/) · [Releases](https://github.com/RaNd250/SquadDock/releases) · [Report an issue](https://github.com/RaNd250/SquadDock/issues)

## Download for Windows

**2027.1.7.0 Beta 1** is available as a public, unsigned pre-release for Windows x64. Choose the installer or portable ZIP:

| Download | How to use |
| --- | --- |
| [**Windows installer (.exe)**](https://github.com/RaNd250/SquadDock/releases/download/v2027.1.7.0-beta.1/SquadDock-2027.1.7.0-Windows-x64-UNSIGNED-BETA-Setup.exe) | Run setup for your Windows user account. |
| [**Portable ZIP**](https://github.com/RaNd250/SquadDock/releases/download/v2027.1.7.0-beta.1/SquadDock-2027.1.7.0-Windows-x64-UNSIGNED-BETA.zip) | Extract the complete ZIP and launch `SquadDock.Windows.exe`. |

[Release notes](https://github.com/RaNd250/SquadDock/releases/tag/v2027.1.7.0-beta.1) · [SHA-256 checksums](https://github.com/RaNd250/SquadDock/releases/download/v2027.1.7.0-beta.1/SHA256SUMS.txt) · [Exact release source](https://github.com/RaNd250/SquadDock/tree/5a285a43e240c51cec92e1cf864549d2c22697fb)

This beta is **not a stable or signed release**. The [exact Windows CI run](https://github.com/RaNd250/SquadDock/actions/runs/53190617968) passed 266 managed tests, installation, startup, uninstallation and synthetic account, invite, recording, diagnostics and updater UI checks. Real PSN and physical audio-device validation of this exact beta remains to be done by users. Code signing is planned but has not been approved.

## What works

- **Party voice:** User live-tested PSN sign-in through the approval page, party creation, sending and receiving invitations, joining parties and two-way voice with version 2027.1.5.0. This was a real user test, not an automated PSN service test.
- **Friends & audio:** Responsive party/friends layout, local playback volume, explicit microphone controls, overlay and local action history.
- **Beta 1 additions:** Account presentation, confirmed right-click friend invitations, optional local diagnostics, and consent-gated recording of incoming party voice to a local WAV file. Recording does not capture your microphone or system audio, and it requires everyone in the party to agree. No automatic upload.
- **Updates:** Optional read-only release checks. Automatic installer execution stays disabled pending signing and restart/rollback validation.

Direct text/voice messages, per-person mute/volume, party kick and session persistence are not available in the pinned bridge. Discord room links / Rich Presence are roadmap items only; a voice relay would require supported service interfaces and participant consent. No Discord integration or Xbox-console release is available. See the [roadmap](https://github.com/RaNd250/SquadDock/blob/5a285a43e240c51cec92e1cf864549d2c22697fb/docs/roadmap.md).

## Source, privacy and signing

The **main branch contains project documentation only** while implementation integration is pending. The exact published beta source is [5a285a43](https://github.com/RaNd250/SquadDock/tree/5a285a43e240c51cec92e1cf864549d2c22697fb). Development continues in [draft PR #23](https://github.com/RaNd250/SquadDock/pull/23).

[Tagged changelog](https://github.com/RaNd250/SquadDock/blob/5a285a43e240c51cec92e1cf864549d2c22697fb/CHANGELOG.md) · [Privacy](https://github.com/RaNd250/SquadDock/blob/5a285a43e240c51cec92e1cf864549d2c22697fb/docs/privacy.md) · [Code-signing policy](https://github.com/RaNd250/SquadDock/blob/5a285a43e240c51cec92e1cf864549d2c22697fb/docs/code-signing-policy.md)

Tagged source documents were written before the beta was published; the release page above records its current unsigned pre-release status. SignPath approval is still pending. Microphone use is explicit. Account sessions remain in memory; no password is entered into SquadDock. Do not post passwords, approval codes or account/session information.

## License and credits

SquadDock's original work uses **AGPL-3.0-or-later** ([LICENSE](LICENSE)). Previously distributed MIT bootstrap material retains its existing permissions and copyright notice ([historical MIT notice](LICENSES/MIT.txt)). Dependencies retain their original licenses; the project license does not relicense upstream code.

Thanks to [Chiaki-ng](https://github.com/chiaki-ng/chiaki-ng), [Chiaki-ng-core](https://github.com/chiaki-ng/chiaki-ng-core) and other upstream contributors. See the [exact beta third-party/runtime notices and corresponding source](https://github.com/RaNd250/SquadDock/blob/5a285a43e240c51cec92e1cf864549d2c22697fb/THIRD_PARTY_NOTICES.md) and [historical provenance](THIRD_PARTY_NOTICES.md). No proprietary PlayStation APK, artwork or credentials are distributed.

SquadDock is unofficial, not affiliated with or endorsed by Sony Interactive Entertainment, and does not imply official PlayStation SDK access or service approval.
