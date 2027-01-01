# Windows x64 portable QA (unsigned, not a release)

This packaging approach for the integrated offline draft does not install an application,
sign or upload anything, create a release, or make a PSN request.
A standalone directory contains its own Python and Tcl/Tk runtime; it is not
a single-file installer and no administrator access is needed. The research
party bridge DLL and its whole runtime closure (libdatachannel peer stack,
libjuice.dll, curl, OpenSSL, Opus, zlib, MinGW runtime) are bundled in a
`bridge/` folder beside the executable, built from pinned sources by the
`build-party-bridge` CI job (see THIRD_PARTY_NOTICES.md for licenses). No
chiaki-offline experiment DLL, SDL2, or external provider is bundled; when
frozen, `pcpsparty/squadbridge.py` loads only that `bridge/` folder.

Build only in a clean Windows x64 virtual environment with CPython 3.14.11
and Tk 9.0.5. Install the exact allowed PyPI wheels shown in
requirements-win-amd64.txt (SHA-256 hashes checked against PyPI metadata):

    python -m pip --isolated install --index-url https://pypi.org/simple --require-hashes --only-binary=:all: --force-reinstall -r packaging/windows/requirements-win-amd64.txt
    python -m pip check
    ./packaging/windows/build-unsigned-qa.ps1 -OutputDirectory (Join-Path $env:TEMP ('SquadDock-qa-' + [Guid]::NewGuid())) -BridgeBundle <path-to-bridge-bundle-folder>

`-BridgeBundle` points at the prebuilt bridge bundle folder (bridge DLL +
libjuice.dll + runtime closure); the CI build-party-bridge job produces it.
The script verifies the PE product name, both four-part version strings,
unsigned Authenticode state, icon, that bridge/peer-stack DLLs appear only
inside `bridge/`, package self-tests (offline sanity, bundled bridge load,
actual Tk initialization) and the negative release signature gate. It copies project and runtime licensing, including the
Tcl/Tk files from the exact [Tcl 9.0.5 CPython source dependency](https://github.com/python/cpython-source-deps/tree/a7144f0b3525a821be299017d4638be091abdef3) and [Tk 9.0.5 CPython source dependency](https://github.com/python/cpython-source-deps/tree/98c29e52c0bd704719c0772d9c1353c234e404b0) used by [CPython 3.14.11](https://github.com/python/cpython/blob/v3.14.11/PCbuild/get_externals.bat).
It records the source revision, runtime versions and all output hashes. PyInstaller
[license](https://pyinstaller.org/en/stable/license.html) permits redistribution
of generated applications subject to their own dependencies' licenses.

The build runs on a standard public-repository GitHub-hosted Windows
runner. Its directory is ephemeral and there is no artifact publication.
Actual user-desktop interaction and physical microphone/speaker compatibility
are not proven by CI. The local microphone diagnostic uses only the Windows
system WinMM library and is not started by smoke tests; fake-meter tests do
not prove physical microphone compatibility.
Before any approved binary release, verify complete redistributable runtime
licenses (including Microsoft runtime DLLs), corresponding source availability,
supported clean Windows hosts, signature authority and the proper release gate.

Combined QA candidate: frozen executables load the bundled research bridge from `bridge/` and fail closed (party section disabled with a reason) when it is missing or unloadable; `--self-test-bridge` verifies the load without Tk. Account sign-in is the research-only code-approval flow (six-digit code approved on the phone or PlayStation App; no password, memory only). The additional --self-test-party-audio uses only synthetic frame/cancellation checks; no device or network. A signed production client and an authorized live Party provider are still required.
