# Third-party notices and upstream repositories

SquadDock's original work is AGPL-3.0-or-later ([full license](LICENSE)).
Previously released MIT material retains its permissions in [LICENSES/MIT.txt](LICENSES/MIT.txt).
Each dependency retains its own copyright and license; the project license is not a relicensing of upstream code.

## Historical upstream code used in early development and research

The main branch contains documentation only. This table records historical
research milestones and their pinned dependencies, not the contents of the
current Windows WinUI QA build. The historical isolated native audio and peer
prototype did not connect to PSN, a live microphone, or the desktop UI. For
the actual 2027.1.6.0 unsigned WinUI QA package, use its
[exact source revision's third-party and runtime notices](https://github.com/RaNd250/SquadDock/blob/95ac818ed112aa43145d1a55a7c51262f1c787e4/THIRD_PARTY_NOTICES.md).
Those identify the pinned Chiaki-ng-core source and redistributable runtime
closure. Every dependency retains its own license; a public beta requires an
exact distribution-license and corresponding-source audit.

| Upstream repository | Version or revision | License | Research use |
| --- | --- | --- | --- |
| [chiaki-ng/chiaki-ng-core](https://github.com/chiaki-ng/chiaki-ng-core) | [d15662d](https://github.com/chiaki-ng/chiaki-ng-core/tree/d15662dce2b301b822911422d3f6dec84da98232) | [AGPL-3.0-or-later](https://github.com/chiaki-ng/chiaki-ng-core/blob/d15662dce2b301b822911422d3f6dec84da98232/LICENSE) | Four pure audio translation units, plus a restricted build-time derivative of its generic peer provider |
| [xiph/opus](https://github.com/xiph/opus) | [1.5.2 / ddbe483](https://github.com/xiph/opus/tree/ddbe48383984d56acd9e1ab6a090c54ca6b735a6); system 1.3.1 for Linux tests | [BSD-style terms](https://opus-codec.org/license/) | Synthetic audio encoding/decoding |
| [paullouisageneau/libdatachannel](https://github.com/paullouisageneau/libdatachannel) | [0.25.0 / af4d275](https://github.com/paullouisageneau/libdatachannel/tree/af4d275e6a61ba3da7ed83dec8d2edb63f51a2bc) | MPL-2.0 | Standard WebRTC transport research |
| [paullouisageneau/libjuice](https://github.com/paullouisageneau/libjuice) | [9924b45](https://github.com/paullouisageneau/libjuice/tree/9924b454794e00237192c799b7d07d9c7b00af2e) | MPL-2.0 | ICE dependency in local-only peer QA |
| [cisco/libsrtp](https://github.com/cisco/libsrtp) | [d33b8ff](https://github.com/cisco/libsrtp/tree/d33b8ffb1491a0b4b58a206889f09800cf7310ab) | BSD-style terms | SRTP dependency |
| [paullouisageneau/usrsctp](https://github.com/paullouisageneau/usrsctp) | [6a768c4](https://github.com/paullouisageneau/usrsctp/tree/6a768c4618ca2442cfda21064075f84ff94c1863) | BSD-style terms | SCTP dependency |
| [SergiusTheBest/plog](https://github.com/SergiusTheBest/plog) | [94899e0](https://github.com/SergiusTheBest/plog/tree/94899e0b926ac1b0f4750bfbd495167b4a6ae9ef) | MIT | Logging dependency |
| [openssl/openssl](https://github.com/openssl/openssl) | [3.0.22 / a279090](https://github.com/openssl/openssl/tree/a279090b9cd6b682a5a178410765a63e619fa2d9) | Apache-2.0 | Cryptographic dependency in offline peer compile QA |

Development evidence: [offline native audio](https://github.com/RaNd250/SquadDock/pull/4),
[isolated peer QA](https://github.com/RaNd250/SquadDock/pull/6),
and [unsigned integrated Windows QA](https://github.com/RaNd250/SquadDock/pull/7).
The Linux synthetic peer test ran in an isolated loopback network. Windows
peer QA compiles/links the provider, but intentionally refuses transport
execution. These early isolated prototypes were not a working PlayStation Party service; they are not the current WinUI QA build.

## Historical runtime and build-tool projects

- [python/cpython](https://github.com/python/cpython), [Python license](https://docs.python.org/3/license.html):
  Python 3.11+ host runtime; Python 3.14.11 used for the unsigned portable QA build.
- [tcltk/tcl](https://github.com/tcltk/tcl) and [tcltk/tk](https://github.com/tcltk/tk):
  Tcl/Tk 9.0.5 in the portable QA build; [Tcl/Tk terms](https://www.tcl.tk/software/tcltk/license.html).
- [libsdl-org/SDL](https://github.com/libsdl-org/SDL/tree/SDL2), [zlib license](https://github.com/libsdl-org/SDL/blob/SDL2/LICENSE.txt):
  optional, separately installed SDL2 runtime for DualSense controller controls.
- [pyinstaller/pyinstaller](https://github.com/pyinstaller/pyinstaller), version 6.22.3,
  [license and distribution exception](https://pyinstaller.org/en/stable/license.html):
  Windows portable packaging tool used in QA only. That historical unsigned QA executable
  included Python/Tcl/Tk, not the native research libraries.

## Related projects surveyed, not copied

- [chiaki-ng/chiaki-ng](https://github.com/chiaki-ng/chiaki-ng) and
  [chiaki-ng/chiaki-ng-swift](https://github.com/chiaki-ng/chiaki-ng-swift):
  related implementations surveyed for architecture and interoperability.
- [isFakeAccount/psnawp](https://github.com/isFakeAccount/psnawp) and
  [speedsorcererdev/PlayStation-Party](https://github.com/speedsorcererdev/PlayStation-Party):
  research leads, not included or linked.

No proprietary PlayStation APK, source, branded asset, credential or account
data is distributed. No Discord or TeamSpeak implementation is copied.

Before distributing any combined binary, verify the exact dependency inventory,
include all applicable copyright and license notices and provide corresponding
source and build instructions as required by the respective licenses.
Upstream-specific permissions do not automatically apply to SquadDock.

PlayStation is a trademark of Sony Interactive Entertainment. SquadDock is
independent and unofficial and is not affiliated with or endorsed by Sony.
