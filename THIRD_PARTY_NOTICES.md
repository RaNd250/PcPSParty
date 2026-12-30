# License and runtime notices

PcPSParty original source, documentation and original project icon artwork are licensed under the MIT license in LICENSE. The logo is independently authored and does not reproduce Sony or PlayStation branding.

The Windows source installer copies only the original PcPSParty files. It does not redistribute Python, Tcl/Tk, SDL2, PyInstaller, NSIS, PlayStation APKs, Chiaki-ng code, or any proprietary assets or account data.

Required host runtime: a separately installed Python 3.11+ with Tkinter. Runtime licenses and notices are supplied by the Python distributor; see [Python license](https://docs.python.org/3/license.html) and [Tcl/Tk license](https://www.tcl.tk/software/tcltk/license.html).

Optional host runtime: SDL2 2.0.14+ for DualSense controller buttons, separately obtained from the official SDL project; see [SDL2 license](https://github.com/libsdl-org/SDL/blob/SDL2/LICENSE.txt). No DLL or native library is included in this repository or installer.

If a future binary installer bundles runtimes or packaging tools, inventory the actual files and their versions and include their applicable license notices in that artifact before distribution. The current source installer does not claim to be a self-contained executable.

PlayStation is a trademark of Sony Interactive Entertainment. PcPSParty is an independent, unofficial research project. No affiliation, endorsement or live PSN integration is implied.

Optional host-only codec development runtime: libopus (not shipped or loaded by the current app/installer). The separately installed reference implementation is BSD-3-Clause; see the [official Opus copyright and patent license terms](https://www.opus-codec.org/license/). This repository includes only an original MIT-licensed Python adapter, not libopus source or binary. Before bundling any runtime, include its exact version-specific copyright/license notices and review the published patent terms. No PSN or other service integration is implied.
