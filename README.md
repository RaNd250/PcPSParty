# SquadDock

Formerly PcPSParty. An independent, open-source research project exploring a desktop client for PlayStation Party voice and text on PC, without requiring a console or Android emulator.

**Status:** Research only. No working PlayStation Network (PSN) integration, party connectivity, authentication or live voice is implemented. An optional Windows-only local microphone level test is separate from simulated rooms. No Sony affiliation, endorsement or official SDK access is implied.

## Goals

- Identify supported, documented ways to access party features from a desktop.
- Define a portable PC client architecture and a local-only UI/audio prototype.
- Evaluate authentication, consent, privacy, security, and platform compatibility before any live integration.
- Keep the implementation and documentation independently authored and openly licensed.

## Boundaries

Do not commit official PlayStation APKs, proprietary code/assets, service credentials, account/session data, intercepted traffic, or private logs. No real PSN login, unauthorized service access, or circumvention is part of the bootstrap. Any future interoperability work must respect applicable law and platform terms, and be independently reviewed before contacting live services.

See [research milestones](docs/research.md).

## License

SquadDock is distributed under the GNU Affero General Public License, version 3 or (at your option) any later version (AGPL-3.0-or-later). See [LICENSE](LICENSE). Earlier MIT-licensed material retains its existing permissions and notice in [LICENSES/MIT.txt](LICENSES/MIT.txt). Third-party products and trademarks belong to their respective owners. No chiaki-ng-core source or binary is included yet.

## Run the offline desktop prototype

Requires Python 3.11+ with Tkinter (included in the standard Windows Python installer when Tcl/Tk is selected). No pip dependencies, console, emulator, or PSN account is required.

Windows PowerShell, from the repository folder:

```powershell
py -3 -m pcpsparty
```

Linux/macOS with Python and Tkinter available:

```sh
python3 -m pcpsparty
```

The prototype simulates joining/creating/leaving rooms, a participant roster, in-memory local text, mute and microphone-mode indicators. Open Mic is the default when you join; mute or leave to stop the simulated active indicator. It remains active when focus changes. Select Push to Talk if preferred, then hold the PTT button or focus it and press Space; releasing, losing focus, muting, leaving, switching rooms or pressing Esc clears PTT. Your chosen mode and mute setting persist across simulated room changes. Joining rooms and changing the simulated microphone indicator never open an audio device. No audio is transmitted. The only possible microphone access is the separate, explicitly started local test below. Exiting the app discards demo data. On Windows, clicking X hides the app in the notification area (system tray). Click the SquadDock icon to reopen, or right-click and choose Exit to quit. If the tray is unavailable, the window minimizes to the taskbar instead. File → Exit always quits. It does **not** connect to PSN.

Model-only smoke check (no display):

```sh
python3 -m pcpsparty --self-test
python3 -m unittest discover -s tests -v
```

On Windows use `py -3` in place of `python3`.

### Optional local microphone test (Windows only)

Choose **Local microphone test**, then **Start local test** to check input.
The default Windows-selected recording input is identified in the dialog and
a peak meter displays its live level for at most 30 seconds. No microphone is
opened automatically by launch, joining a room, choosing Open Mic, or unmuting.
Stop / mute input, the app mute control, room changes, closing or minimizing
the dialog/main window, hiding to tray, and exiting stop the test. A device
error or lack of data stops the test; if the driver cannot close, the app exits
rather than keeping a hidden capture session. Restart only by clicking Start.

The meter uses the built-in Windows WinMM API and bounded in-memory PCM
buffers that are erased before reuse; no audio recording to files, playback,
voice codec/transport integration, or PSN is involved. No extra DLL is
redistributed. The native driver and GUI tests use injected synthetic inputs;
physical microphone hardware, driver compatibility and real chat are
**not yet verified**. See [local microphone diagnostic](docs/local-mic-diagnostic.md)
and [Privacy](docs/privacy.md).

### Optional DualSense controls (offline demo)

The app can optionally read a controller recognized by SDL2 as a PS5 controller. It does not remap system controls, send controller outputs, modify firmware or access the microphone. The dedicated microphone button toggles the local mute indicator once per press when SDL exposes its MISC1 binding. The optional R1 checkbox enables hold-to-PTT only in Push to Talk mode. Controller input is disabled by default, must be enabled and selected explicitly, and acts only while the app has focus and a demo room is joined; disconnect requires selecting again. Release held buttons before using controls after focus/connection changes.

- On Windows, obtain the appropriate SDL2 runtime (2.0.14+) from [official SDL releases](https://github.com/libsdl-org/SDL/releases), extract it outside the repository, and set `$env:SQUADDOCK_SDL2 = "C:\path\to\SDL2.dll"` in PowerShell before starting. The former `PCPSPARTY_SDL2` environment variable remains supported. Do not copy the DLL into this repository.
- On Linux/macOS, the app attempts to locate the installed SDL2 library, or accepts an absolute library path through the same variable. No SDL2 is needed for mouse/keyboard use.
- Select **Enable / select controller**, choose a detected controller, and confirm the mapping status. If the microphone button is unavailable, mouse/keyboard mute still works; a controller shown only as generic/XInput is not treated as DualSense without verification.

References: [SDL2 button enum](https://wiki.libsdl.org/SDL2/SDL_GameControllerButton), [button availability](https://wiki.libsdl.org/SDL2/SDL_GameControllerHasButton), [attachment state](https://wiki.libsdl.org/SDL2/SDL_GameControllerGetAttached). Physical DualSense behavior over USB/Bluetooth has not been tested yet. Hardware acceptance: test a short press, long hold, release, disconnect/reconnect and focus change; verify mute toggles only once per deliberate press, and R1 never activates without the opt-in and PTT mode. Controller indicators remain simulated; they do not capture audio or connect to PSN. A mute event also stops an active local microphone test.

### Windows per-user source installer

A free PowerShell installer is provided for Windows with an existing Python 3.11+ and Tkinter. It copies original project files into `%LOCALAPPDATA%\PcPSParty`, creates a Start menu shortcut with the original project icon, and includes the AGPL license, preserved MIT notice and runtime notices. No administrator access, bundled Python/SDL2, or external download is required. Review the script and run it from the checked-out project:

```powershell
.\scripts\install.ps1 -PythonExe "C:\path\to\python.exe"
```

Use the **SquadDock** Start menu shortcut. To uninstall, run:

```powershell
& "$env:LOCALAPPDATA\PcPSParty\scripts\uninstall.ps1"
```

The internal Python module name `pcpsparty`, installation directory `%LOCALAPPDATA%\PcPSParty`, and the legacy install marker are intentionally retained for compatibility with existing installs and saved controller configuration. Only the visible application and shortcut names change to SquadDock. The uninstaller recognizes both the new SquadDock shortcut and the former PcPSParty shortcut, only when they point to the verified installation. The installer intentionally refuses an existing installation or conflicting shortcut rather than overwriting unknown files. Use File → Exit or tray → Exit before uninstalling. It does not require the Python launcher (`py`). Follow normal Windows script execution policies; no security-setting bypass is required or provided.

This is a source installer, not a standalone or signed setup EXE. The Windows install/uninstall flow must be tested on a Windows machine before claiming verification. See [runtime and license notices](THIRD_PARTY_NOTICES.md).

### Optional native audio research

The [offline Chiaki audio adapter](native/chiaki-offline/README.md) compiles selected public upstream audio sources and tests generated samples. It is not shipped with the source installer or connected to the UI/PSN. No real microphone, peer transport or party integration is implemented by this probe.

### Optional desktop overlay

Enable **Show overlay** in the main window and choose a screen corner. This is a separate always-on-top desktop window showing the local demo room, mock roster and simulated microphone state. On Windows the app attempts to apply click-through and no-activation styles to its own window only. If those styles are unavailable, it explicitly indicates topmost-only behavior; hide the overlay before gaming to avoid intercepting clicks. The overlay is hidden by default and closes when the app exits. A click-through overlay can remain enabled while the main window is in the tray. No game hooks, injected libraries, capture, input interception, or anti-cheat bypass are used.

Intended for windowed/borderless games; visibility over exclusive fullscreen games is not guaranteed. Controller input remains foreground-only. No real party voice, PSN connection or audio activity is represented. Windows implementation references: [layered windows](https://learn.microsoft.com/windows/win32/winmsg/window-features), [SetWindowLongPtr](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowlongptra), [SetWindowPos](https://learn.microsoft.com/en-us/windows/desktop/api/winuser/nf-winuser-setwindowpos).

### PlayStation account sign-in

The main window has **Open official account page (not connect)**. Clicking it opens only the official Sony account-management URL linked by the [PlayStation account page](https://www.playstation.com/en-gr/your-account-for-playstation/). The app does not open a browser until explicitly clicked, read browser cookies, collect credentials, or connect to PSN. Signing in to Sony in the browser alone does not authorize SquadDock; an approved application identity and scopes are still required. If the browser sign-in finishes but the app stays disconnected, that is the expected current behavior, not a hidden session.

Select **Start local OAuth demo** to rehearse a provider-neutral login. It opens the default system browser to a temporary local simulation, not Sony; no password or account data is requested. Click **Approve local demo** and the browser returns automatically to the loopback callback on a random 127.0.0.1 port. The app displays a local-demo completion with no PSN session. If the browser does not open, **Copy demo URL** copies only the local simulation URL. If the browser cannot follow the local redirect, **Paste demo callback** accepts only this attempt's exact generated synthetic loopback URL, once. Never paste a Sony login callback.

The prototype uses PKCE S256, one-use state, an exact callback origin/path, an isolated synthetic exchange, expiry/cancellation, in-memory-only state, and shuts the listener after completion. No credentials, real token exchange, persistent session, live provider, or PSN login is implemented. See [RFC 7636](https://www.rfc-editor.org/rfc/rfc7636) and [RFC 8252](https://www.rfc-editor.org/rfc/rfc8252). Only an independently verified, authorized provider configuration and secure OS credential vault should enable a future live flow.

The provider-neutral mock exchange tests additionally cover explicit approval, exact HTTPS authorization/token allowlists, PKCE-bound code exchange, strict JSON response validation, approved scopes, expiration and cancellation. The mock transport is supplied only by synthetic test fixtures; there is no real HTTP token transport or configured Sony provider. Tokens never persist to disk.

## Code signing policy

Windows release signing through SignPath Foundation is planned, not yet
approved or available. See the [Code signing policy](docs/code-signing-policy.md)
and [Privacy](docs/privacy.md).

### Integrated unsigned QA build

This draft combines the local browser rehearsal, signing readiness and separate synthetic native audio test. The portable Windows QA bundle is unsigned, not a release or installer, and omits the native research DLL and SDL2. Live account, party and peer-voice capabilities remain closed; synthetic completion never grants them. See [Windows QA instructions](packaging/windows/README.md).
