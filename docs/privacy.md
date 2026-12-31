# Privacy

This page describes the current offline SquadDock prototype, not a future
live service. No PlayStation account is needed for the current prototype.

- Demo rooms, participants and messages are simulated in memory. They are
  discarded when the process exits.
- No telemetry, advertising, analytics or statistics are transmitted by the
  prototype. Voice is never transmitted. Launch, simulated room entry,
  simulated Open Mic and unmuting never open a microphone.
- The separate Windows-only local microphone test opens a Windows-selected
  recording input only after clicking Start in its visible dialog. It computes
  a scalar peak level from four short volatile PCM buffers; completed buffers
  are erased before reuse and on shutdown. No audio is written to a file,
  retained as a recording, played or transmitted. Input stops after 30 seconds,
  on mute, closing, minimizing/hiding, room changes, exit or device failure.
  If closing the native device fails, the app exits; driver-owned memory is
  retained only until process termination to avoid releasing it while in use.
  This diagnostic is not connected to a simulated room, audio codec, or Sony.
- The optional controller reads local, user-selected controller input. The
  separate desktop overlay does not inject code into games or capture video.
- The PSN sign-in (research) opens Sony's live PlayStation sign-in page in
  your browser only after an explicit confirmation. You sign in with Sony on
  Sony's own page; the app never sees passwords or browser cookies. When you
  paste the redirect URL back, the app talks directly to Sony's token
  endpoint over HTTPS (pinned to `auth.api.sonyentertainmentnetwork.com`)
  and keeps the access token, refresh token and account ID in memory only —
  never written to disk, logs, exported diagnostics or fixtures. Sign out or
  exit clears them. This flow mirrors chiaki-ng's Remote Play OAuth login,
  is research-only (Remote Play scopes, no party access), is not a
  Sony-sanctioned integration and is excluded from shipped builds; see
  [psn-login-chiaki-parity.md](psn-login-chiaki-parity.md). See also the
  [PlayStation privacy policy](https://www.playstation.com/legal/privacy-policy/).
- The source installer copies project files locally and creates a Start menu
  shortcut. It can be removed with the documented uninstaller.

Before adding live party voice, document the actual account-token storage,
what data is exchanged with Sony and other participants, microphone access,
network address exposure, deletion/revocation controls, and dependency
privacy policies. Do not publish a live build under this prototype policy.

A test-only unsigned portable bundle may include the Python and Tcl/Tk runtimes; it requires no installation or admin access. It does not bundle native audio experiments, SDL2 or live service credentials.

Contact: hello@squadock.cc. Do not send sensitive account information.
