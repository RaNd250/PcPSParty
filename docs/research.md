# Research milestones

**Current status:** This document preserves the original, historical research
milestones. Since then, the user live-tested Windows 2027.1.5.0 PSN approval,
party creation, invitations, joining and two-way voice. An unsigned Windows
WinUI 2027.1.6.0 QA build has passed CI; its live validation remains pending.
See the [current project status](../README.md) and [draft implementation PR #23](https://github.com/RaNd250/SquadDock/pull/23).
The main branch remains documentation-only.

1. **Capability and source survey:** Review official public documentation and reputable open-source projects. Record original links, licenses, and verified capabilities versus unconfirmed claims.
2. **Interoperability and safety review:** Determine whether a supported PC party interface exists, what authorization is required, and what is legally and operationally appropriate. Avoid unsupported assumptions.
3. **Local-only prototype:** Create UI, settings, and audio/text interfaces using local mocks. No PSN calls or credentials.
4. **Integration decision:** Use only a documented, authorized interface if available; otherwise report the blocker and keep the prototype local.
5. **Verification:** Add repeatable local tests, accessibility checks, explicit security/privacy review, and independently reviewed documentation before any live integration.

No PlayStation APK, source extraction, proprietary assets, tokens, private messages, or captured traffic belongs in Git. Keep any legitimately obtained research material outside the repository and respect its license.

## Initial source comparison

| Project | Observed capability | Limitations and licensing |
| --- | --- | --- |
| [Chiaki-ng for Apple platforms](https://apps.apple.com/gb/app/chiaki-ng/id6829672217) / [Swift client](https://github.com/chiaki-ng/chiaki-ng-swift) / [C++ core](https://github.com/chiaki-ng/chiaki-ng-core) | The Apple application advertises Party voice chat without a console. | Swift and core are AGPL-licensed. A Windows voice implementation has not been independently verified. Review the actual architecture, scope, and license requirements before considering reuse. |
| [PSNAWP](https://github.com/isFakeAccount/psnawp) | Open-source Python wrapper with group text messaging functionality. | MIT; voice party connectivity has not been demonstrated from this evidence. |
| [PlayStation-Party](https://github.com/speedsorcererdev/PlayStation-Party) | Experimental listen-only party project. | Connection remains unresolved; not a verified working client. |
| Tustin experimental Party project | One-commit TODO/research lead. | No verified license or functioning voice implementation; do not reuse code. |

Official reference: [PlayStation App](https://www.playstation.com/en-gb/playstation-app/) for mobile; [PS Remote Play for PC and Mac](https://www.playstation.com/en-gb/support/games/playstation-remote-play-on-pc-and-mac/) requires a console. The official PlayStation App Android listing is [com.scee.psxandroid](https://play.google.com/store/apps/details?id=com.scee.psxandroid).

At the time of this initial survey, the Apple client was the strongest interoperability research lead, not proof of a working desktop Windows implementation. During the original PcPSParty research phase, no implementation or account login had been tested. Any authorized, legitimately obtained APK research material is kept private and outside Git; do not distribute, commit, or reuse proprietary source/assets, credentials, or extracted private data.

The original PcPSParty documentation was released under MIT, whose notice and existing permissions are preserved. SquadDock now uses AGPL-3.0-or-later. See [third-party source provenance](../THIRD_PARTY_NOTICES.md) for the later draft research builds that compile pinned upstream audio and peer-transport components. None of those draft implementations has been merged into the documentation-only main branch.
