# SquadDock

Formerly PcPSParty. An independent, open-source research project exploring a desktop client for PlayStation Party voice and text on PC, without requiring a console or Android emulator.

**Status:** Research build. A native research bridge (chiaki-ng-core, bundled by CI in the unsigned QA package) exposes experimental Windows controls for PSN code approval, friends, invites and party audio; session material stays in memory and is never logged. This is not a sanctioned integration. An optional Windows-only local microphone level test is separate. No Sony affiliation, endorsement or official SDK access is implied.

## Goals

- Identify supported, documented ways to access party features from a desktop.
- Define a portable PC client architecture and a local-only UI/audio prototype.
- Evaluate authentication, consent, privacy, security, and platform compatibility before any live integration.
- Keep the implementation and documentation independently authored and openly licensed.

## Boundaries

Do not commit official PlayStation APKs, proprietary code/assets, service credentials, account/session data, intercepted traffic, or private logs. The PSN sign-in is a research-only code-approval flow through chiaki-ng-core — not a sanctioned integration; the sign-in code and approval URL are shown to the signer only, and all session material stays in memory and clears on sign out or exit (the earlier browser-OAuth research flow is documented historically in [docs/psn-login-chiaki-parity.md](docs/psn-login-chiaki-parity.md)); unauthorized service access or circumvention is never part of the bootstrap. Any future interoperability work must respect applicable law and platform terms, and be independently reviewed before contacting live services.

See [research milestones](docs/research.md).

## License

SquadDock is distributed under the GNU Affero General Public License, version 3 or (at your option) any later version (AGPL-3.0-or-later). See [LICENSE](LICENSE). Earlier MIT-licensed material retains its existing permissions and notice in [LICENSES/MIT.txt](LICENSES/MIT.txt). Third-party products and trademarks belong to their respective owners. No chiaki-ng-core source is included in this repository; the unsigned QA package carries a research bridge binary built by CI from the pinned upstream sources, with the corresponding-source and AGPL obligations detailed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Run the Windows client

Download the versioned **SquadDock-Windows-x64-UNSIGNED-QA** artifact from the draft WinUI CI run, extract the complete ZIP and launch `SquadDock.Windows.exe`. No Python installation or separate Python GUI is needed. See [CHANGELOG](CHANGELOG.md), [WinUI architecture and limits](docs/csharp-port.md) and [third-party credits and licenses](THIRD_PARTY_NOTICES.md).

User live-tested version 2027.1.5.0: login, party creation, send/receive invitation and voice in both joined parties. Version 2027.1.7.0 is a draft unsigned Windows QA candidate with the 1.6 party layout and playback controls, cached account identity, read-only update checks, optional local debug diagnostics, confirmed single-friend invitations, and explicit-consent incoming party voice recording. The new Windows build and recording/device behavior still require validation; recordings are not microphone input and are saved locally, subject to Windows Documents sync settings. Individual peer volume/mute, provider aliases, direct chat and session persistence are not available in the pinned bridge. No sanctioned integration, signed release or Sony affiliation. The optional per-user unsigned beta setup is documented in [Windows installer](docs/windows-installer.md); the stable updater cannot install it.

## Legacy Python reference (development only)

Requires Python 3.11+ with Tkinter (included in the standard Windows Python installer when Tcl/Tk is selected). No pip dependencies, console or emulator is required for the UI. Party features need the native research bridge (see below).

Windows PowerShell, from the repository folder:

```powershell
py -3 -m pcpsparty
```

Linux/macOS with Python and Tkinter available:

```sh
python3 -m pcpsparty
```

See the [desktop layout and keyboard shortcuts](docs/desktop-ui.md). **Conversation** explains why text chat and direct calls are unavailable.

On **Party**, press **Sign in (code)**: a six-digit code and an approval link appear; approve them on your phone or the PlayStation App and the client signs you in — no password is entered or seen by the app. After sign-in the friends list and incoming invites refresh automatically (every 30 s and 10 s) and stay in memory only. Enter a party ID to **Join party**, or **Create party**; **Enable mic** starts Windows microphone capture (it stops on Mute/Leave), and the party speaker plays received audio with a local mute toggle. The **Voice & Devices** tab lists every Windows microphone and speaker device for the party audio sessions, plus local checks (microphone level test, test tone). **Show overlay** opens an always-on-top window with the live party: party ID and stage, your mic state, and one row per member with nickname, talking/muted marker and PSN avatar (fetched in memory from the friends list; an initials chip stands in when unavailable). On Windows, clicking X hides the app in the notification area (system tray). Click the SquadDock icon to reopen, or right-click and choose Exit to quit. If the tray is unavailable, the window minimizes to the taskbar instead. File → Exit always quits.

Party features are fail-closed: they require the native research bridge DLL. The unsigned QA package ships it in a `bridge/` folder beside the executable; from source, `pcpsparty/squadbridge.py` searches the usual build locations. Without a usable bridge every party control stays disabled with a reason — the app never simulates a bridge.

Offline sanity check (no display, no devices, no network):

```sh
python3 -m pcpsparty --self-test
python3 -m unittest discover -s tests -v
```

On Windows use `py -3` in place of `python3`.

### Optional local microphone test (Windows only)

Choose **Microphone test**, then **Start local test** to check input.
The default Windows-selected recording input is identified in the dialog and
a peak meter displays its live level for at most 30 seconds. No microphone is
opened automatically by launch or sign-in. Closing or minimizing the
dialog/main window, hiding to tray, and exiting stop the test. A device error
or lack of data stops the test; if the driver cannot close, the app exits
rather than keeping a hidden capture session. Restart only by clicking Start.
The Sound section's microphone dropdown selects the party capture device
(used by Enable mic); the local test always checks the system default input.

The meter uses the built-in Windows WinMM API and bounded in-memory PCM
buffers that are erased before reuse; no audio recording to files, playback,
voice codec/transport integration, or PSN is involved. No extra DLL is
redistributed. The native driver and GUI tests use injected synthetic inputs;
physical microphone hardware, driver compatibility and real chat are
**not yet verified**. See [local microphone diagnostic](docs/local-mic-diagnostic.md)
and [Privacy](docs/privacy.md).

### Windows per-user source installer

A free PowerShell installer is provided for Windows with an existing Python 3.11+ and Tkinter. It copies original project files into `%LOCALAPPDATA%\PcPSParty`, creates a Start menu shortcut with the original project icon, and includes the AGPL license, preserved MIT notice and runtime notices. No administrator access, bundled Python/SDL2, or external download is required. Review the script and run it from the checked-out project:

```powershell
.\scripts\install.ps1 -PythonExe "C:\path\to\python.exe"
```

Use the **SquadDock** Start menu shortcut. To uninstall, run:

```powershell
& "$env:LOCALAPPDATA\PcPSParty\scripts\uninstall.ps1"
```

The internal Python module name `pcpsparty`, installation directory `%LOCALAPPDATA%\PcPSParty`, and the legacy install marker are intentionally retained for compatibility with existing installs. Only the visible application and shortcut names change to SquadDock. The uninstaller recognizes both the new SquadDock shortcut and the former PcPSParty shortcut, only when they point to the verified installation. The installer intentionally refuses an existing installation or conflicting shortcut rather than overwriting unknown files. Use File → Exit or tray → Exit before uninstalling. It does not require the Python launcher (`py`). Follow normal Windows script execution policies; no security-setting bypass is required or provided.

This is a source installer, not a standalone or signed setup EXE. The Windows install/uninstall flow must be tested on a Windows machine before claiming verification. See [runtime and license notices](THIRD_PARTY_NOTICES.md).

### Optional native audio research

The [offline Chiaki audio adapter](native/chiaki-offline/README.md) compiles selected public upstream audio sources and tests generated samples. It is not shipped with the source installer or connected to the UI/PSN. No real microphone, peer transport or party integration is implemented by this probe.

### Optional desktop overlay

Enable **Show overlay** in the main window and choose a screen corner. This is a separate always-on-top desktop window showing the live party: party ID and stage, your microphone state, and one row per member with nickname, a talking/muted marker and the member's PSN avatar (decoded in memory with Pillow when available; an initials chip otherwise). It is display-only: no game interaction, hooks, audio or capture. On Windows the app attempts to apply click-through and no-activation styles to its own window only. If those styles are unavailable, it explicitly indicates topmost-only behavior; hide the overlay before gaming to avoid intercepting clicks. The overlay is hidden by default and closes when the app exits. A click-through overlay can remain enabled while the main window is in the tray. No game hooks, injected libraries, capture, input interception, or anti-cheat bypass are used.

Intended for windowed/borderless games; visibility over exclusive fullscreen games is not guaranteed. Windows implementation references: [layered windows](https://learn.microsoft.com/windows/win32/winmsg/window-features), [SetWindowLongPtr](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowlongptra), [SetWindowPos](https://learn.microsoft.com/en-us/windows/desktop/api/winuser/nf-winuser-setwindowpos).

### PlayStation account sign-in (research)

**Sign in (code)** starts a code-approval exchange in the native chiaki-ng-core bridge: the window shows a six-digit user code and an approval URL; you open the URL on your phone (or the PlayStation App) and approve the sign-in, and the client signs you in as soon as you do. If no browser can open, the approval URL is copied to the clipboard instead. You can cancel a running exchange, and **Sign out** — and exiting the app — clears all session material from memory. The sign-in code and approval URL are shown to the signer only; they are never logged, persisted or exported, and error messages never echo codes, tokens or URLs.

This is a research implementation, not a sanctioned integration: reproducing a PlayStation client identity in a non-Sony client may violate Sony's terms and can expose the signing-in account to enforcement. All tests run fully offline; no test contacts Sony.

## Code signing policy

Windows release signing through SignPath Foundation is planned, not yet
approved or available. See the [Code signing policy](docs/code-signing-policy.md)
and [Privacy](docs/privacy.md).

### Integrated unsigned QA build

The portable Windows QA bundle is unsigned, not a release or installer: it carries its own Python/Tcl/Tk runtime plus the native research bridge and its full runtime closure in a `bridge/` folder beside the executable (no SDL2 or external providers). Party capabilities are research-grade (chiaki-ng-core); a signed production client and an authorized live Party provider are still required. See [Windows QA instructions](packaging/windows/README.md).
