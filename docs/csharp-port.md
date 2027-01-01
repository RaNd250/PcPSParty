# C# / WinUI 3 port — design and Milestone 1 scope

> Historical migration design: the former Python/Tk client, its source installer, tests and packaging workflows have been retired from the active source tree. Historical references document provenance only. The supported Windows executable is SquadDock.Windows.exe; use the current README and Windows CI for actual builds.


Research prototype, same posture as the rest of this repository: not a
Sony-sanctioned integration, no live PSN calls from CI, no real credentials,
NPSSO values, passwords or 2FA anywhere in source, fixtures or logs. This
document describes the planned `windows/` C# + WinUI 3 client that will
eventually replace `pcpsparty/` (Python/Tk) as SquadDock's Windows client.
The Python client, its tests, `packaging/windows/` and the existing
workflows are unaffected by this port and keep working exactly as before.

## 1. Solution and project layout

```
windows/
  SquadDock.sln
  src/
    SquadDock.Core/            net8.0 class library (no WinUI reference)
      SquadBridge/              P/Invoke + managed wrapper over squadbridge.h
      Psn/                      OAuth sign-in ported from pcpsparty/psn.py
      Storage/                  token persistence boundary
      Models/                   shared UI view-state shapes
    SquadDock.Windows/         net8.0-windows10.0.19041.0, WinUI 3 desktop app
  tests/
    SquadDock.Core.Tests/       net8.0, xUnit
```

`SquadDock.Core` is deliberately WinUI-free and builds and tests on Linux —
this is what lets `SquadDock.Core.Tests` run in CI without a Windows runner
(Milestone 1's CI still only runs on `windows-latest` since the end-to-end
gate publishes and self-tests the WinUI executable, but nothing in
`SquadDock.Core` *requires* Windows). `SquadDock.Windows` references
`SquadDock.Core` and adds only what genuinely needs the Windows App SDK:
XAML, the navigation shell, and (in a later milestone) NAudio/WASAPI device
enumeration and DPAPI/Credential Locker token storage.

`SquadDock.Windows` builds unpackaged by default
(`<WindowsPackageType>None</WindowsPackageType>`, `WindowsAppSDKSelfContained`)
so CI can `dotnet publish -r win-x64 --self-contained true` into a portable
QA folder with no installed Windows App SDK runtime and no MSIX signing
identity required. MSIX packaging is documented (section 6) but not enabled
in Milestone 1.

## 2. P/Invoke design over squadbridge.h

`native/chiaki-party/squadbridge.h` is a C ABI: an opaque `SbBridge*`, UTF-8
C strings, two non-reentrant callbacks, and `SB_ERR_*` result codes
(non-negative is success). The C# layer mirrors this in three files under
`SquadDock.Core/SquadBridge/`:

- **`SquadBridgeError.cs`** — a `SquadBridgeError` enum with one member per
  `SB_*` constant (same numeric values), plus `ToSquadBridgeError(int)` and
  `ToErrorText()` extension methods mirroring `pcpsparty/squadbridge.py`'s
  `ERROR_TEXT` table.
- **`SquadBridgeNative.cs`** — `internal static class SquadBridgeNative`
  with one `[DllImport("squaddock_party_bridge_shared", CallingConvention =
  CallingConvention.Cdecl)]` declaration per exported `sb_*` function,
  matching the header's calling convention exactly (the bridge is built with
  GCC/MinGW; there is no stdcall export in this ABI). UTF-8 input strings use
  `[MarshalAs(UnmanagedType.LPUTF8Str)]`, which the .NET marshaler
  null-terminates and frees correctly without any manual byte-array work.
  Heap-allocated `char*`/`char**` *outputs* (`sb_status_json`,
  `sb_friends_json`, `sb_invitations_json`, `sb_qr_state_json`) are kept as
  raw `IntPtr` rather than auto-marshaled strings, because the header
  distinguishes two very different ownership rules that auto-marshaling
  would blur: a heap JSON payload must be freed with `sb_free_string`, while
  a static error message (`err_out` on every call that has one) must
  *never* be freed. The managed wrapper reads each pointer with
  `Marshal.PtrToStringUTF8` and only calls `sb_free_string` on the payload
  pointer, never on `err_out`.
- **`ISquadBridgeNativeApi`** (also in `SquadBridgeNative.cs`) — an internal
  interface with one method per `sb_*` export, plus a default
  `SquadBridgeNativeApi` implementation that forwards 1:1 to the `DllImport`
  declarations. This is the "native function table" the client depends on
  instead of calling `SquadBridgeNative` directly, so `SquadDock.Core.Tests`
  can supply a fake table (`FakeSquadBridgeNativeApi`, allocating real
  unmanaged UTF-8 buffers with `Marshal.StringToCoTaskMemUTF8` so the
  marshal/free round trip is exercised exactly as it would be against the
  real DLL) and exhaustively test marshaling, error mapping and callback
  delivery on every platform CI runs on, without the native library ever
  being present.

### Callbacks, threading and lifetime

`SbStatusFn`/`SbPlaybackFn` are declared as `[UnmanagedFunctionPointer(CallingConvention.Cdecl)]`
delegates. The header is explicit that they "may fire on bridge-owned
threads at any time... must not re-enter the bridge and must not block," and
that `status_json`/`samples` are **only valid during the call**. `SquadBridgeClient`
honors this by:

1. Wrapping the caller's managed `Action<string>`/`Action<ReadOnlyMemory<short>>`
   in a trampoline delegate that copies the data synchronously (`Marshal.PtrToStringUTF8`
   for status, `Marshal.Copy` into a fresh `short[]` for PCM) before returning
   — nothing touches the native pointer after the call returns.
2. Keeping the trampoline delegate as an instance field **and** pinning it
   with `GCHandle.Alloc` for the client's lifetime, so the CLR-generated
   unmanaged thunk the native side holds a function pointer to cannot become
   collectible while `sb_open` still references it. Both handles are freed
   in `Dispose`.
3. Guarding every call with a single `lock` in `SquadBridgeClient`, so a
   disposed client deterministically returns `SquadBridgeError.NotOpen`
   instead of touching a freed handle (mirrors `pcpsparty/squadbridge.py`'s
   `self._closed` checks). This does not change the *native* non-reentrancy
   contract — callers must still not call back into the client from a
   status/playback callback — it only makes the managed wrapper itself safe
   against concurrent `Dispose()`.
4. `Dispose()` is idempotent: a second call is a no-op, matching
   `pcpsparty.squadbridge.SquadBridge.close()`.

`ISquadBridge` (public) exposes this as a clean, no-`IntPtr` managed surface;
`SquadBridgeClient.TryOpen(...)` (mirrors `SquadBridge.try_open` in Python)
never throws on a missing/incompatible native library — it returns
`(null, reason)` so the UI can disable the Party/Friends/Voice tabs instead
of crashing, exactly like the current Tk client does today.

## 3. PSN sign-in

Two sign-in paths exist in this project, and Milestone 1 ports the first one
fully and stubs the second as a direct bridge pass-through:

1. **OAuth authorization-code paste-back**, ported from `pcpsparty/psn.py`
   (itself a port of chiaki-ng's `QmlBackend::psnLoginUrl`/`initPsnAuth`) into
   `SquadDock.Core/Psn/`: `PsnAuthConfig.cs` (chiaki-ng's public Remote Play
   client identity and endpoints — not a SquadDock secret, already public in
   this repository's Python client), `PsnTokens.cs`, `PsnAccountId.cs` (the
   8-byte little-endian base64 account ID, `FromUserId`/`ToUserId`),
   `IPsnHttpTransport.cs` (the HTTP seam), and `PsnOAuthClient.cs`
   (authorize-URL builder with a random hole-punch `duid`, redirect-URL code
   parser, authorization-code exchange, refresh-token exchange). Every
   validation rule from the Python module is preserved: HTTPS-and-host
   allowlisting of the Sony auth authority before any request, a 64 KiB
   response cap, strict `application/json` content-type checking, rejection
   of duplicate JSON object keys, printable-ASCII token validation, and
   sanitized error messages that never echo a URL, code or token.
2. **Bridge-backed NPSSO / QR sign-in** (`sb_sign_in_npsso`,
   `sb_qr_sign_in_start`/`sb_qr_sign_in_cancel`/`sb_qr_state_json`) is already
   fully covered by `ISquadBridge` (section 2) — there is no separate OAuth
   client needed for this path, since the native bridge does the PSN HTTP
   work itself. A later milestone's Party tab will call `ISquadBridge.QrSignInStart`
   directly, the same way `pcpsparty/gui.py`'s "Sign in (code)" button does
   today.

**Caveats, carried over unchanged from `pcpsparty/psn.py` and
`docs/psn-login-plan.md`:** the OAuth scopes are Remote Play scopes only and
grant no PS Party access; using chiaki-ng's client identity from a non-Sony
client is not a sanctioned integration and may violate Sony's terms; this
stays behind the research label and the project's release gate for any
shipped build; tokens are never written to disk, logs, exported diagnostics
or repository fixtures.

**Structured/destructuring logging boundary:** `PsnTokens`, `PsnHttpRequest`
and `SquadBridge/ISquadBridge.cs`'s `SquadBridgeJsonResult` have explicit,
redacted `ToString()` overrides specifically so a secret never survives
ordinary string interpolation or `Console.WriteLine`. `PsnHttpResponse` has
no such override and its `Body` is a raw, unredacted byte array. All of these
overrides (and the absence of one on `PsnHttpResponse`) are bypassed by
structured/destructuring loggers (for example Serilog's `{@Value}` or any
logger that serializes public properties instead of calling `ToString()`) —
those would still walk straight past the redaction and print `AccessToken`,
`Url`, `Headers`, `Body` or `Json` in full. No logger exists anywhere in this
project yet, and none should be added casually: if and when one is, these
types must never be passed to a structured/destructuring sink, and any
logging of them must explicitly call (or otherwise go through) the redacted
`ToString()` above, never the raw object — `PsnHttpResponse` in particular
must never be logged at all until it has its own redaction.

## 4. Secure token storage

`ITokenStore` (`SquadDock.Core/Storage/`) is the persistence boundary.
Milestone 1 ships only `InMemoryTokenStore`: tokens never survive process
exit, matching both the native bridge's own "everything is in-memory" policy
and pcpsparty's current behavior. A planned (not yet implemented, gated on
the release checklist in `docs/psn-login-plan.md`) Windows-layer
`DpapiTokenStore` in `SquadDock.Windows` would implement the same interface
using either:

- `System.Security.Cryptography.ProtectedData` (DPAPI, `CurrentUser` scope)
  to encrypt a serialized `PsnTokens` blob written under the user's local app
  data folder, or
- `Windows.Security.Credentials.PasswordVault` (Credential Locker) storing
  the access/refresh tokens as a named credential.

Either way, swapping it in is a single composition-root change (construct
`DpapiTokenStore` instead of `InMemoryTokenStore`) with no change to
`PsnOAuthClient`, `ISquadBridge` or the UI, because nothing outside
`Storage/` depends on a concrete store.

## 5. Audio path

`native/chiaki-party/squadbridge.h`'s contract is PCM-only: the bridge never
captures audio itself (`sb_send_microphone` takes caller-supplied int16 PCM,
exactly 960 samples/20 ms at 48 kHz mono) and delivers decoded party audio
back through `SbPlaybackFn` at the same rate/format. This matches
`pcpsparty/party_audio.py`'s `CapturePump`/`SpeakerSink` design and
`docs/voice-architecture.md`'s framing, so the Windows layer's job is purely
device I/O, not codec or transport work:

- **Capture → bridge:** NAudio `WasapiCapture` (or `WaveInEvent` for parity
  with the current WinMM-based client) feeding fixed 20 ms/960-sample
  frames into `ISquadBridge.SendMicrophone`.
- **Bridge → playback:** `SbPlaybackFn` frames queued into a bounded buffer
  and rendered through NAudio `WasapiOut`/`BufferedWaveProvider`.
- **Device enumeration/routing:** `NAudio.CoreAudioApi.MMDeviceEnumerator`
  populates the `AudioDeviceInfo` list (`SquadDock.Core/Models/AudioDeviceInfo.cs`)
  for the Voice & Devices tab's mic/speaker pickers, mirroring
  `pcpsparty/party_audio.py`'s `enumerate_mic_devices`/`enumerate_speaker_devices`
  ("System default" as device id `-1`, plus every enumerated device).

None of this is implemented yet: Milestone 1's Voice & Devices tab shows the
device pickers and controls disabled, with no capture, playback or bridge
call wired up, so no microphone is ever opened by this milestone's code.

## 6. MSIX packaging and the SignPath signing gate

Per `docs/signpath/README.md` and `docs/code-signing-policy.md`, the project
is not enrolled with SignPath and has no signing credentials — every build
from CI must stay clearly marked as an unsigned QA artifact, never
published as a release. `SquadDock.Windows.csproj` defaults to
`<WindowsPackageType>None</WindowsPackageType>` (unpackaged) specifically so
CI does not need a packaging identity or certificate to produce a runnable,
testable build; the CI job's publish step writes a `BUILD-INFO.txt` into the
output folder stating **"UNSIGNED QA PROTOTYPE, NOT A RELEASE"** for the
same reason the Python client's `build-unsigned-qa.ps1` never uploads to a
release channel.

A later, separate milestone can add MSIX packaging behind an opt-in MSBuild
property set (not the default unpackaged path), parameterized so CI does
not need it: `<WindowsPackageType>MSIX</WindowsPackageType>`,
`<GenerateAppInstallerFile>false</GenerateAppInstallerFile>`, and a
`Package.appxmanifest` with no `PackageCertificateKeyFile` committed to the
repository (Visual Studio/CI would generate a local test certificate for
unsigned MSIX validation only).

Note: `SquadDock.Windows.csproj` already sets
`<EnableMsixTooling>true</EnableMsixTooling>` today, ahead of that later
milestone. That's unrelated to packaging — it works around a Windows App
SDK bug where `dotnet build` fails PRI generation with MSB4062
(`Microsoft.Build.Packaging.Pri.Tasks.ExpandPriContent` cannot be loaded;
microsoft/WindowsAppSDK#4889). `WindowsPackageType=None` still wins over
`EnableMsixTooling`, so the build stays unpackaged and unsigned.
Real signing follows `docs/signpath/README.md`'s checklist unchanged: a
sample MSIX/EXE artifact generates the SignPath artifact configuration,
signing only runs from the protected `release-signing` GitHub environment on
a reviewed release ref (never from a PR or this CI workflow), and
`scripts/verify-windows-signature.ps1`-equivalent verification happens
before any publication — none of that applies to `windows-csharp-ci.yml`,
which only ever produces unsigned QA artifacts with a 7-day retention, same
as this repository's other QA workflows' short retention windows.

## 7. Testing strategy

`SquadDock.Core.Tests` (xUnit 2.9.x, `Microsoft.NET.Test.Sdk` 17.11.x) runs
on `net8.0` with **zero** native library, network access, or credentials:

- **SquadBridge:** `SquadBridgeErrorTests` (every `SB_*` code round-trips
  through `ToSquadBridgeError`/`ToErrorText`); `SquadBridgeClientTests`
  (open/close, double-dispose, calls-after-dispose all return `NotOpen`,
  empty-argument local rejection before the native call, every `sb_*`
  method's error-code mapping, JSON success/failure round trips including
  *which* buffer gets `sb_free_string`'d and which doesn't, and
  status/playback callback delivery with PCM copied out before the trampoline
  returns) against `FakeSquadBridgeNativeApi`; `SquadBridgeNativeSignatureTests`
  (reflection over `SquadBridgeNative` confirms every expected `sb_*` export
  has a `[DllImport]` declaration with the right library name and
  `CallingConvention.Cdecl`, so a header rename/removal fails CI instead of
  failing silently at runtime).
- **Psn:** `PsnOAuthClientTests` (authorize-URL shape and duid randomness,
  redirect-URL parsing for valid/missing-code/error-param/malformed/duplicate-key/
  too-long inputs, token exchange and refresh over `FakePsnHttpTransport`
  covering HTTP errors, OAuth `error` fields, non-JSON content types,
  malformed JSON, duplicate JSON keys, and every invalid-`expires_in` shape);
  `PsnAccountIdTests` (encode/decode round trip, the known chiaki-ng test
  vector, and rejection of out-of-range/malformed input on both sides).
- **Storage:** `InMemoryTokenStoreTests` (save/load/clear/overwrite,
  null-argument rejection).
- **Models:** confirms `AppTabs.All` is exactly the 4 PR #22 tabs in order
  with their exact titles, and that `MainShellState.Initial` starts offline.

CI (`windows-csharp-ci.yml`) adds one more gate that nothing above can cover:
a **launch self-test** of the actual compiled `Squadock.Windows.exe` (next build; older releases use `SquadDock.Windows.exe`).
Because WinUI 3's `Application.Start` can fail on a headless
`windows-latest` runner with no interactive desktop/XAML island,
`Program.cs` (with `DISABLE_XAML_GENERATED_MAIN` set in the csproj) checks
for `--self-test` *before* calling `Application.Start` and instead runs
`SelfTest.Run()`, which verifies — without ever touching WinUI/XAML runtime
or the display — that the `SquadDock.Core` assembly loads, that
`SquadBridgeNative` still declares every expected `sb_*` P/Invoke method,
that `PsnOAuthClient.BuildAuthorizeUrl()` produces a well-formed URL, and
that `resources.pri` — the compiled XAML/PRI resource index an unpackaged
(`WindowsPackageType=None`) publish always places next to the executable,
with compiled page markup (`*.xbf`) embedded inside it rather than published
as loose files — is present and matches the SHA-256 recorded in
`resources.pri.sha256` (written by a `WriteResourcesPriHash` MSBuild target
that runs `AfterTargets="Publish"` in `SquadDock.Windows.csproj`). A magic
signature check and an ASCII/UTF-8 search for the `App.xbf`/`MainWindow.xbf`
resource-map entry names run too, but only as preliminary diagnostics: a
genuine published `resources.pri` truncated to its first 16 KiB (then
zero-padded back to the original length) keeps a valid magic and both names
while discarding ~98.8% of the real index, so only the SHA-256 match decides
pass/fail (this deliberately does *not* use
`Assembly.GetManifestResourceNames()`, which checks an unrelated
managed-resource mechanism and would pass even with no WinUI resources
published at all); it prints a one-line JSON summary and exits 0 or 1
accordingly. CI treats a non-zero exit as a build failure, and runs five
negative self-tests against copies of the publish output: `resources.pri`
deleted, replaced with garbage, truncated to 64 bytes, truncated to a
16 KiB prefix and zero-padded to the original length, and with
`resources.pri.sha256` deleted — to confirm the check actually fails closed
in each case.

## 8. Feature-parity checklist vs PR #22

PR #22 (`feature/responsive-windows-ui-20270101`, merged into
`fix/psn-login-chiaki-parity` at `59239fc`) is `pcpsparty/gui.py`'s
`PartyWindow`: a single Tk window with a 4-tab `ttk.Notebook` (**Party**,
**Conversation**, **Voice & Devices**, **Friends**), responsive layout via
`pcpsparty/presentation.py`, a desktop overlay, system tray integration, and
full native-bridge wiring (QR sign-in, join/leave/mute/invite, friends and
invitations polling, mic/speaker device selection and capture/playback).

| Area | Milestone 1 (this PR) | Remaining |
| --- | --- | --- |
| Solution/project layout, CI | Done | — |
| SquadBridge P/Invoke + managed client | Done (all 21 exports, fully unit-tested against a fake) | Wiring into the UI; real-DLL integration test in CI |
| PSN OAuth paste-back sign-in | Done (`PsnOAuthClient`, fully unit-tested) | Wiring into the Party tab's UI; this flow is not actually used by `pcpsparty/gui.py` today (it uses QR sign-in), so parity here is "ported and tested," not "replacing an existing UI control" |
| PSN QR/code-approval sign-in | Covered by `ISquadBridge.QrSignInStart`/`QrState` | UI: code display, approval-URL link, cancel button, polling loop |
| Token storage | `InMemoryTokenStore` only | `DpapiTokenStore`/Credential Locker (section 4) |
| 4-tab navigation shell | Done (`NavigationView`, exact tab titles, research-prototype banner) | Live content per tab (below) |
| Party: join/leave/mute/invite | Disabled placeholders | Wire to `ISquadBridge`; status polling loop; party member roster |
| Conversation: text chat, DMs | Disabled placeholders (native bridge has no text-chat API — same "unavailable" state as the Tk client) | No native API exists yet; unchanged until the bridge gains one |
| Voice & Devices: mic/speaker selection, capture/playback | Disabled placeholders | NAudio WASAPI wiring (section 5) |
| Friends: list, invite, accept invitation | Disabled placeholders | Wire to `ISquadBridge.FriendsJson`/`InvitationsJson`/`AcceptInvitation`/`InviteFriends`; periodic refresh (30 s / 10 s, matching `pcpsparty/gui.py`) |
| Desktop overlay, system tray | Not started | Later milestone; WinUI 3 equivalents (AppWindow layered window; `Windows.UI.Notifications` or a tray helper) need their own design pass |
| Responsive layout | Not started | `AppTabs`/`MainShellState` give the shape; actual adaptive WinUI layout (`AdaptiveTrigger`/`VisualStateManager`) is a later milestone |
| MSIX packaging, signing | Documented (section 6), not enabled | Gated on SignPath enrollment, same as the Python client |

## 9. Shared code with the paused Xbox C# prototype

`origin/qa/xbox-console-offline-compile-20270101`'s `xbox/src/SquadDock.Core/`
(`AppState.cs`, `Reducer.cs`, `Services.cs`, `Palette.cs`) is a **different**
kind of application from this port, and very little of it is directly
reusable:

- It targets legacy-format UWP (`net462`-era `TargetPlatformIdentifier=UAP`,
  `LangVersion 7.3`, C# 7.3-only syntax, no SDK-style csproj) for an Xbox
  console build, not `net8.0`/`net8.0-windows10.0.19041.0` SDK-style WinUI 3.
  There is no binary or source-level sharing possible between a UWP
  `net462`-ish project and a net8.0 class library without retargeting one of
  them, which is out of scope for this milestone.
- It is **fully offline by design**: `Services.cs`'s only implementations
  are `OfflineFixtureService` (fixture JSON) and `UnavailableAudioService`
  (always unavailable) — there is no PSN, squadbridge, or network code at
  all in the Xbox prototype to share with this port's `SquadBridge`/`Psn`
  namespaces.
- `AppState`/`Reducer` implement a small Redux-style reducer over a fixed
  4-screen, keyboard/gamepad-driven UI (`Party`/`Friends`/`Voice`/`Settings`,
  with per-screen focus indices and a `NoticeCode` for "not implemented"
  banners). This project's `MainShellState` (section on Models above) is
  intentionally **not** a reducer for Milestone 1 — see the docstring on
  `MainShellState.cs` — because this client's state changes come from
  asynchronous bridge status/friends/invitations snapshots rather than
  discrete input actions. If a later milestone introduces an explicit
  reducer once real bridge wiring lands, the Xbox prototype's
  action/reducer *shape* (immutable state, pure `Reduce(state, action)`,
  wire-format enums) is a reasonable pattern to reuse, even though the code
  itself is not binary-shareable across the two target platforms.
- The one genuinely shared concept is naming/structure: both prototypes use
  a small, enumerated set of "screens"/"tabs" exposed as a C# `enum` plus a
  parallel display-metadata list (Xbox's `Screen` + `Wire.ToWire`; this
  port's `AppTab` + `AppTabs.All`). Keeping that shape consistent is a
  documentation/convention decision, not a code-sharing one.

Conclusion: no code extraction from the Xbox prototype into `SquadDock.Core`
is planned. If a true cross-platform core ever makes sense, it would need a
shared class library retargeted to a TFM both a UWP/Xbox head and a WinUI 3
desktop head can reference (e.g. `netstandard2.0` or a multi-targeted
`net8.0`/`uap10.0` library) — a larger, separate restructuring than this
milestone's scope.


## Milestone 2 — Windows preview

Account & Login is the default page; Party & Friends is responsive, and Settings holds disabled audio controls. Conversation remains hidden until actual bridge support. A missing bridge is reported as unavailable; a loaded bridge that is signed out shows Signed out. Party, friends and invitation operations run from explicit actions, with error handling and fake-bridge unit tests. The shell does not initiate a network refresh automatically. Mic capture and code sign-in are not wired in this WinUI milestone, so those controls stay disabled; relay-only party controls are gated by current account and party state.

The file token store encrypts before writing, with a CurrentUser DPAPI implementation for Windows and a fake protector for offline tests. The runtime keeps the in-memory store until the persistence lifecycle is validated. Existing authentication and native transport remain unchanged. No live PlayStation Network, audio or Windows hardware interaction was tested by automated tests; Windows CI compiles and packages the unsigned QA preview.


## Single-client migration — approval and native dependency

WinUI is the intended single Windows client; Python is the parity reference, not a second final client. This increment wires the existing bridge approval adapter to user-initiated start, status polling, cancel and browser-open actions. Approval codes and URLs are transient UI values only, never persisted or logged. A loaded bridge with unavailable status is not reported as missing or confirmed signed out. The unchanged native bridge tree and existing exact bundle digest are pinned for CI. The DLL closure is application-local; a separate headless smoke opens an empty bridge, reads the signed-out status and closes it, without sign-in or PSN traffic.

Remaining migration: validate actual user approval/login and join; party-create/refresh and invitation UX, audio capture/playback and device selection, local tests, avatars, tray/overlay/controller parity and physical Windows tests. This remains an unsigned draft QA candidate, not an installed replacement until those checks and the user's acceptance.


Party/audio increment: native party creation and live-stage state, signed-in periodic friend/invitation refresh, roster speaking flags only from actual bridge data, initials fallback and validated provider-avatar URLs. The Windows-only pinned NAudio WinMM adapter drives local playback and 48 kHz mono capture; fixed 960-sample frames are transmitted only after explicit mic enable in a live party and stopped on mute/leave/signout/disconnect. Local test tone and mic peak are independent of PSN. Offline tests validate framing and fail-closed capture; physical sound and hardware have not been tested. Tray/overlay/controller parity and end-user login/party/audio verification remain outstanding.


Desktop parity: the close button hides into the native tray only if the notification icon was successfully created, with Open/Mute/Exit and mic state in its tooltip. A normal app-owned always-on-top party overlay displays roster and mic/speaker status (exclusive fullscreen compatibility not promised). A default-off Windows-compatible gamepad View-button toggle requires both explicit opt-in and a live party, with edge tests. Actual DualSense native mute-button/HID mapping and physical controller tests remain unverified. No game injection, global keyboard hooks or independent client.


Windows interactive QA: `WindowsPackageType=None`, `WindowsAppSDKSelfContained=true` and self-contained .NET x64 publish keep managed and native framework files adjacent to the executable; extract the entire folder, not only the exe. [Microsoft deployment guidance](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps). CI launches the normal app and uses Windows UI Automation for the account page, signed-out bridge, navigation and close-to-tray/app-owned restore callback only when an interactive session exists. Service session and missing Explorer shell are separately reported; headless success is not claimed as interactive launch. Actual Sony approval, party, hardware capture, physical controller mapping and fullscreen overlay remain user QA.


### Versioned WinUI QA

The C# client retains the actual approved WinUI left navigation (Account & Login, Party & Friends, Settings) and system theme. Visible title, file/product version and CI manifest derive from the canonical `Version` property, using the existing YYYY.M.NNN.0 sequence. The next iteration follows the Python baseline's 2027.1.3.0 without another final client. The interactive smoke captures actual offline UI screenshots at wide and narrow sizes; launch `Squadock.Windows.exe` (next build; older releases use `SquadDock.Windows.exe`) from the extracted full QA folder, not the old Python `SquadDock.exe` shortcut.


## 2027.1.5.0 — verified party status and invitations

The pinned native serializer's non-null party branch emits one missing outer close (`]}` instead of `]}}`); signed-out/null-party output was valid, so login/friends could succeed but starting a party broke account and party parsing. Compatibility is restricted to that exact compact status shape, including known ordered keys and types; arbitrary truncation, absent status and unknown party deny actions. Native serializer one-character correction/rebuild is a tracked upstream follow-up; no change to the installed native/auth bundle in this build. Party ID/stage are only shown from bridge status. Background polls no longer set the explicit user-action busy gate. Invite friends uses explicit selection and confirmation, checks the same current party ID again immediately before the existing native CSV method, and surfaces native errors. No auto-invite. Provider friends' avatar URLs are validated HTTPS and actually loaded with visible initials fallback; roster profiles use same-account friend data when available, because the native member status has no avatar_url.

### Prioritized PS App capability matrix

Supported existing bridge: account approval/sign-out, create/join/leave, current named party and roster/stage, outgoing selected friend invitations, incoming party/game invitations, friends presence and title, voice frames, local mic/speaker/mute, overlay. User confirmed PSN approval, Create Party, outgoing invite and peer joining/talking, incoming invite and joining/talking using Windows 2027.1.5.0. Physical controller, avatars and subsequent 2027.1.6.0 live behavior remain user QA.

Next only if an authorized supported contract becomes available: active-party list and party notifications, owner-only kick, individual mute/volume, invite links; then direct/group messages (text/voice/media), friend search/requests, block/report/privacy. These are not exposed by the current ISquadBridge exports; no fake controls or undocumented endpoint implementation. Official PS App features: https://www.playstation.com/en-ca/support/games/playstation-app-features/ ; party voice features: https://www.playstation.com/en-us/support/games/ps5-party-voice-chat/ ; blocking: https://www.playstation.com/en-gb/support/account/block-players/ . PS Store/downloads, console storage and Share Screen are out of scope.


## 2027.1.6.0 — local playback, history, member layout

Current-party and roster share one card. Voice moves beside it (then stacks when narrow). Playback arms only after explicit successful party entry, waits for confirmed live status, attempts once, clears on cancellation/disconnect/expiry, and never starts microphone capture. Local party volume controls mixed PCM only. Provider `muted` / `talking` fields are displayed as reported, not local peer muting. Existing bridge roster has no profile URL, avatar, alias or party-name field; friend records expose `avatar_url` and `online_id`. No per-peer audio source or local mute/volume export exists. Member contextual actions thus expose copy online ID and label unsupported per-peer features. Source audit did not establish any authorized public interface for additional capabilities.

Overlay uses documented Windows App SDK [Desktop Acrylic backdrop](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/system-backdrop-controller) with user-controlled tint and dimmed inactive rows, subject to OS transparency/high-contrast fallback. Local history stores only typed timestamp/action/result/optional selected invitation count, capped at 200, with clear and storage failure reporting. No sensitive identifiers, raw bridge messages, account/session material or audio. The code flow and native binary remain unchanged.

Restart persistence and refresh are still unavailable from the active bridge contract: existing managed DPAPI and OAuth abstractions are not connected to the active native approval session, and no supported session renewal/import/export interface was established. Avoid a parallel login mechanism.


## 2027.1.8.0 — single active Windows client

The Windows source tree, setup and active build workflow are C#/WinUI only. The obsolete Python GUI and packaging entrypoints/workflows are removed from the active branch without rewriting history or removing historical license texts. Native bridge source and immutable validated artifact remain unchanged. The machine-wide installer targets native x64 Program Files, creates the unambiguous common Start Menu name SquadDock (Windows), and offers checked post-install launch after releasing maintenance markers; silent setup never launches. Existing per-user data and unrelated old shortcuts are untouched.
