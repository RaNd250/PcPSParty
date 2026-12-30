# License and runtime notices

PcPSParty is distributed under AGPL-3.0-or-later; see LICENSE. Previously distributed MIT-licensed original material retains its existing permissions and copyright notice in LICENSES/MIT.txt. The logo is independently authored and does not reproduce Sony or PlayStation branding.

The Windows source installer copies only the original PcPSParty files. It does not redistribute Python, Tcl/Tk, SDL2, PyInstaller, NSIS, PlayStation APKs, Chiaki-ng code, or any proprietary assets or account data.

Required host runtime: a separately installed Python 3.11+ with Tkinter. Runtime licenses and notices are supplied by the Python distributor; see [Python license](https://docs.python.org/3/license.html) and [Tcl/Tk license](https://www.tcl.tk/software/tcltk/license.html).

Optional host runtime: SDL2 2.0.14+ for DualSense controller buttons, separately obtained from the official SDL project; see [SDL2 license](https://github.com/libsdl-org/SDL/blob/SDL2/LICENSE.txt). No DLL or native library is included in this repository or installer.

If a future binary installer bundles runtimes or packaging tools, inventory the actual files and their versions and include their applicable license notices in that artifact before distribution. The current source installer does not claim to be a self-contained executable.

PlayStation is a trademark of Sony Interactive Entertainment. PcPSParty is an independent, unofficial research project. No affiliation, endorsement or live PSN integration is implied.

Candidate dependency (not currently included): [chiaki-ng-core](https://github.com/chiaki-ng/chiaki-ng-core), AGPL-3.0-or-later. If incorporated, retain upstream copyright and license notices and comply with the applicable source distribution requirements for the combined work. Do not assume additional app-store distribution permissions granted specifically to the upstream maintainers apply to PcPSParty.
