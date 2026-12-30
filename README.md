# PcPSParty

An independent, open-source research project exploring a desktop client for PlayStation Party voice and text on PC, without requiring a console or Android emulator.

**Status:** Research only. No working PlayStation Network (PSN) integration, party connectivity, authentication or voice support is implemented. No Sony affiliation, endorsement or official SDK access is implied.

## Goals

- Identify supported, documented ways to access party features from a desktop.
- Define a portable PC client architecture and a local-only UI/audio prototype.
- Evaluate authentication, consent, privacy, security, and platform compatibility before any live integration.
- Keep the implementation and documentation independently authored and openly licensed.

## Boundaries

Do not commit official PlayStation APKs, proprietary code/assets, service credentials, account/session data, intercepted traffic, or private logs. No real PSN login, unauthorized service access, or circumvention is part of the bootstrap. Any future interoperability work must respect applicable law and platform terms, and be independently reviewed before contacting live services.

See [research milestones](docs/research.md).

## License

MIT for original contributions in this repository. Third-party products and trademarks belong to their respective owners.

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

The prototype simulates joining/creating/leaving rooms, a participant roster, in-memory local text, mute and microphone-mode indicators. Open Mic is the default when you join; mute or leave to stop the simulated active indicator. It remains active when focus changes. Select Push to Talk if preferred, then hold the PTT button or focus it and press Space; releasing, losing focus, muting, leaving, switching rooms or pressing Esc clears PTT. Your chosen mode and mute setting persist across simulated room changes. No microphone/audio device is opened, no audio is transmitted, and no data leaves the process. Closing the app discards demo data. It does **not** connect to PSN.

Model-only smoke check (no display):

```sh
python3 -m pcpsparty --self-test
python3 -m unittest discover -s tests -v
```

On Windows use `py -3` in place of `python3`.
