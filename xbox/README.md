# SquadDock for Xbox consoles: offline prototype (milestone 2)

A first, **Windows-CI-built, console-unverified** source prototype for running SquadDock *on* an Xbox console as an installed UWP app. It is an offline, controller-first, ten-foot interface over fictional sample data.

## Status (read this first)

| Claim | State |
| --- | --- |
| Pure UI state model and its tests | Verified: 25 Python state and guard tests passed on Linux and Windows. |
| C# port of that state, plus C# conformance runner | Verified: C# conformance runner compiled and passed 24 vectors, zero failures. |
| UWP project, manifest, XAML page | Verified: Windows MSBuild compiled C#/XAML and created an unsigned x64 Debug APPX (0 errors, 0 build warnings). No deployment or runtime test. |
| Runs on a console | **No.** Nothing has been run on Xbox hardware or in Developer Mode. |
| Microsoft Store eligibility, certification | **Not established.** Developer Mode is not retail and proves nothing about live services. |
| Xbox or PlayStation service integration | **None, by design.** |

Build evidence: [Windows compile QA](https://github.com/RaNd250/SquadDock/actions/runs/53075378991), exact source head `2b50bfd6b753d4728f8685477e98d9381715e46e`. A separate QA artifact run retains only the unsigned Debug APPX.

Unverified choices are marked "set to your installed SDK" or "confirm on hardware" in the files themselves.

## What it does

- Four sections: **Party**, **Friends**, **Voice**, **Settings**.
- D-pad up/down moves focus; A selects; B dismisses the notice; D-pad left/right or LB/RB switches section. Keyboard equivalents exist for desktop smoke runs (arrows, Enter, Esc, PageUp/PageDown).
- Party and Friends show **fictional** entries from `fixtures/fixtures.json`, each labelled "Sample". Selecting an entry only shows an "unavailable in this prototype" notice.
- Voice shows a static "not available" state. Its two buttons only show a notice.
- Settings (text size 100/125/150 %, high-contrast theme, reduce-motion flag) really work, but are **not persisted**.

## Privacy and safety constraints (enforced where testable)

- The manifest declares **no capabilities**: no `internetClient`, no `microphone`, no webcam. The package cannot use the network or capture audio. `core/test_guards.py` fails if a capability is added.
- No `MediaCapture`, `AudioGraph`, HTTP, socket, browser sign-in, or platform social API appears anywhere in shipped source (the same guard test scans for it).
- No recording, no background work, no ongoing party chat, no microphone capture.
- No Xbox Live, PlayStation Network, OAuth, credentials, private endpoints, protocol copying, impersonation, or third-party/platform artwork.
- UWP chat send/receive APIs are documented as unsupported on Xbox, and Xbox background audio playback is not evidence that background voice would be allowed. Neither is used here.

## Layout

```
xbox/
  core/            pure state model (squaddock_state.py), shared vectors.json, tests
  fixtures/        fictional sample data read by Python tests AND the app (packaged as Content)
  src/SquadDock.Core/   C# port of the state model + service interfaces + palette (no UWP deps)
  src/SquadDock.Xbox/   legacy-format UWP project, manifest, App, MainPage
  tests/SquadDock.Core.Conformance/   .NET console runner: C# reducer vs core/vectors.json
  assets-src/      logo.svg source
  tools/           generate_assets.py (stdlib PNG generator), Smoke-Package.ps1 (manual Windows smoke)
```

Design notes:

- **State is the single source of truth.** `MainPage` renders `AppState`, turns input into `AppAction`s, and moves real Button focus to match, so system focus and Narrator stay attached to real controls.
- **Service abstraction.** The UI depends on `IPartyService`, `IFriendsService`, `IAudioService`. Only `OfflineFixtureService` and `UnavailableAudioService` exist; a guard test asserts that. Any future implementation would need its own review and must not bypass the notes above.
- **Layout.** The app relies on the platform's default visible bounds (it does not opt into edge-to-edge drawing) plus a 32 px inner padding. Not verified on a real TV.
- **Mouse mode.** `App.xaml` sets `RequiresPointerMode="WhenRequested"` so the app never asks for Xbox mouse mode. Recalled from the gamepad/remote guidance, not re-checked; confirm on hardware.
- **Manifest device family** is `Windows.Universal` (min 10.0.14393.0), x64, so the same package can be smoke-run on a Windows PC. A PC run is not evidence about Xbox. Whether to switch to `Windows.Xbox` is left open for the packaging milestone.
- **Accessibility.** Every focusable control has an `AutomationProperties.Name`; the notice is a live region; focus is shown by a text marker and a thicker border, never colour alone; the palette is checked for contrast (7:1 text, 3:1 focus/accent) by `test_guards.py`. Not yet audited: the default Button template's own visual states (pressed/pointer-over) may differ from the palette, Narrator on real hardware, and the OS high-contrast setting (the app's toggle is independent).
- **Known gaps:** section switching is shoulder/D-pad-sideways only (the tab strip is not focusable); no virtual keyboard input yet; no persistence; no localisation; placeholder artwork only.

## Tests you can run without Windows (Python 3 only)

```sh
python3 -m unittest discover -s xbox/core -v
```

This runs the state-model vectors and invariants, fixture sanity, manifest/capability guards, asset-name consistency, PNG generator header checks, forbidden-API/network text scan, and palette contrast. It checks **text and data only**; it does not compile any C# or XAML.

## Windows prerequisites for the native build

1. Windows 10/11 with **Visual Studio 2019 or 2022**, workload **Universal Windows Platform development**.
2. A **Windows 10 SDK** (`TargetPlatformVersion` in the csproj is `10.0.19041.0`; *set to your installed SDK*). 10.0.14393.0 is the documented floor for non-game Xbox UWP packages; the prototype raises the minimum to 10.0.15063.0 because `UIElement.PreviewKeyDown` is believed to need it (confirm on the API page; lower it if not).
3. NuGet restore access on the build machine (package `Microsoft.NETCore.UniversalWindowsPlatform`, version `6.2.14` in the csproj; *set to a version available to your Visual Studio*). The built app itself stays offline.
4. **Python 3** to generate the PNG assets (they are intentionally not committed), and optionally the **.NET SDK** for the C# conformance runner.
5. To deploy to a console: an Xbox in **Developer Mode**, paired with the PC, using Visual Studio with `x64` and *Remote Machine*. VS can create a local test certificate (`*_TemporaryKey.pfx` in the project folder; git-ignored, and the guard tests tolerate that one name); do not commit certificates or keys. Guard tests skip `bin/`, `obj/`, `.vs/` and package output.

Not required and not used: the GDK or Xbox Extensions (GDKx). Those need Microsoft program eligibility that nobody has assumed here, and nothing in this prototype touches them.

## Manual smoke steps (Windows)

```powershell
.\xbox\tools\Smoke-Package.ps1              # assets, Python tests, optional C# conformance, unsigned x64 MSBuild
dotnet run --project xbox\tests\SquadDock.Core.Conformance -- xbox   # only the C# vectors
```

The script never signs, deploys or uploads. The PNGs referenced by the manifest do not exist until `tools/generate_assets.py` runs, so a build without it fails on missing assets; that is expected and not a code bug.

## Exact remaining prerequisites before any stronger claim

1. Reproduce the verified Windows build locally with `tools/Smoke-Package.ps1`. The QA package is intentionally unsigned and is not an installable retail Store app.
2. Run the C# conformance runner; both sides must pass the same `core/vectors.json`.
3. Confirm the csproj/SDK/NuGet versions against the installed toolchain.
4. Deploy to a Developer Mode console and verify: launch, D-pad/A/B/shoulder input, focus visibility at TV distance, visible bounds and margins, text sizes, Narrator, high contrast, suspend/resume.
5. Decide the device family and packaging (`Windows.Universal` vs `Windows.Xbox`), the real publisher identity, and Store policy for a non-game app. UWP games are no longer accepted by the Xbox Store; this app is not a game, but eligibility is not approval.
6. Only then consider milestones 3 and 4 in `docs/roadmap.md` (audio on hardware; authorized service interfaces), each with its own privacy and platform review.

## Sources (official Microsoft documentation, read by the project owner before this prototype)

- UWP app architecture on Xbox and development options (Visual Studio plus Developer Mode, x64)
- Device families for Store packages; Xbox UWP FAQ; UWP limitations on Xbox (chat APIs unsupported)
- Gamepad and remote interactions (10-foot focus and navigation)
- GDK overview: GDKx is restricted and not assumed here
