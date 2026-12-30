# License and runtime notices

SquadDock is distributed under AGPL-3.0-or-later; see LICENSE. Previously distributed MIT-licensed original material retains its existing permissions and copyright notice in LICENSES/MIT.txt. The logo is independently authored and does not reproduce Sony or PlayStation branding.

The Windows source installer copies only the original SquadDock files. It does not redistribute Python, Tcl/Tk, SDL2, PyInstaller, NSIS, PlayStation APKs, Chiaki-ng code, or any proprietary assets or account data.

Required host runtime: a separately installed Python 3.11+ with Tkinter. Runtime licenses and notices are supplied by the Python distributor; see [Python license](https://docs.python.org/3/license.html) and [Tcl/Tk license](https://www.tcl.tk/software/tcltk/license.html).

Optional host runtime: SDL2 2.0.14+ for DualSense controller buttons, separately obtained from the official SDL project; see [SDL2 license](https://github.com/libsdl-org/SDL/blob/SDL2/LICENSE.txt). No DLL or native library is included in this repository or installer.

If a future binary installer bundles runtimes or packaging tools, inventory the actual files and their versions and include their applicable license notices in that artifact before distribution. The current source installer does not claim to be a self-contained executable.

PlayStation is a trademark of Sony Interactive Entertainment. SquadDock is an independent, unofficial research project. No affiliation, endorsement or live PSN integration is implied.

Candidate dependency (not currently included): [chiaki-ng-core](https://github.com/chiaki-ng/chiaki-ng-core), AGPL-3.0-or-later. If incorporated, retain upstream copyright and license notices and comply with the applicable source distribution requirements for the combined work. Do not assume additional app-store distribution permissions granted specifically to the upstream maintainers apply to SquadDock.

Research adapter (not bundled): `native/chiaki-offline` optionally compiles four pure-audio translation units from the pinned chiaki-ng-core checkout d15662dce2b301b822911422d3f6dec84da98232 and links a separately provided Opus library for synthetic QA. No upstream code or binary is included in this repository or installer. Any combined distribution must comply with AGPL-3.0-or-later and corresponding source, retain upstream credits/license terms, and include all applicable Opus/runtime dependency notices. See the [adapter documentation](native/chiaki-offline/README.md).

Unsigned portable QA package (not released): PyInstaller 6.22.3 bundles Python and Tcl/Tk for a test-only Windows x64 executable. The [PyInstaller license](https://pyinstaller.org/en/stable/license.html) includes a distribution exception. Build-tool versions and hashes are pinned in packaging/windows/requirements-win-amd64.txt. Its output includes the project's AGPL and historical MIT notices, Python distribution license, Tcl/Tk core terms and an inventory. It excludes SDL2, Chiaki/Opus research binaries and any real service credentials. A final audit of all redistributable runtime libraries, source availability, and notices is required before public distribution.

Optional Windows local level test: uses the operating-system WinMM.dll through Python's standard-library ctypes. The API bindings are independently authored against [Microsoft Win32 API documentation](https://learn.microsoft.com/en-us/windows/win32/multimedia/managing-waveform-audio-recording). No WinMM binaries, new embedded third-party source, or optional library are redistributed by this change. The diagnostic remains separate from the Chiaki/Opus synthetic adapter.
