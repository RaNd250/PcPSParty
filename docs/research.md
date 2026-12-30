# Research milestones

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

The Apple client is the strongest current interoperability research lead, not proof that a desktop Windows implementation will work. No implementation or account login was tested for PcPSParty. Any authorized, legitimately obtained APK research material is kept private and outside Git; do not distribute, commit, or reuse proprietary source/assets, credentials, or extracted private data.

PcPSParty now uses AGPL-3.0-or-later for project distribution while preserving earlier MIT grants and notices. No external implementation has been imported. Review attribution, corresponding source, dependency licenses and distribution requirements before incorporating Chiaki-ng or related components. Upstream software licensing is separate from permission to access PlayStation Network.

## Core library evaluation

The public [chiaki-ng-core](https://github.com/chiaki-ng/chiaki-ng-core) repo is the C++23 component used by the Apple frontend. The evaluation pin is [d15662d](https://github.com/chiaki-ng/chiaki-ng-core/tree/d15662dce2b301b822911422d3f6dec84da98232), referenced by the Swift frontend. The upstream README lists Windows support and the repository contains Party Voice abstractions and unit tests. This is a promising library evaluation, not independent evidence that standalone PSN Party Voice runs on Windows or that the service authorizes this integration. First check offline build and test support without compiling or wiring live service authentication in PcPSParty. Keep the existing UI and independent audio work usable while the evaluation is pending.
