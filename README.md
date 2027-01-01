# SquadDock

An independent, open-source research project exploring a desktop client for PlayStation Party voice and text on PC, without requiring a console or Android emulator.

**Status:** Research only. No working PlayStation Network (PSN) integration, party connectivity, authentication or voice support is implemented. No Sony affiliation, endorsement or official SDK access is implied.

## Goals

- Identify supported, documented ways to access party features from a desktop.
- Define a portable PC client architecture and a local-only UI/audio prototype.
- Evaluate authentication, consent, privacy, security, and platform compatibility before any live integration.
- Keep the implementation and documentation independently authored and openly licensed.

## Boundaries

Do not commit official PlayStation APKs, proprietary code/assets, service credentials, account/session data, intercepted traffic, or private logs. No real PSN login, unauthorized service access, or circumvention is part of the bootstrap. Any future interoperability work must respect applicable law and platform terms, and be independently reviewed before contacting live services.

See [research milestones](docs/research.md). See also the [product roadmap](docs/roadmap.md), including the future Xbox console target.

## License

SquadDock is licensed under the GNU Affero General Public License, version 3 or (at your option) any later version (**AGPL-3.0-or-later**). See [LICENSE](LICENSE). Previously distributed MIT-licensed material retains its existing permissions and copyright notice in [LICENSES/MIT.txt](LICENSES/MIT.txt).

We gratefully acknowledge the Chiaki-ng contributors and the open-source libraries used in our research builds. See [Third-party notices and upstream repositories](THIRD_PARTY_NOTICES.md) for precise source provenance, licenses and what is actually used. Dependencies retain their original licenses. Third-party trademarks belong to their respective owners.

The main branch currently contains project documentation only; the implementation and research builds are in draft pull requests. No live PSN client or signed release is available yet.
