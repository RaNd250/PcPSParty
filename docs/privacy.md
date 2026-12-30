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
- The PlayStation sign-in button opens the official account page in your
  browser only after you click it. Sign-in data is handled by that website;
  the app does not receive cookies, passwords or account tokens. See
  [PlayStation privacy policy](https://www.playstation.com/legal/privacy-policy/).
- The optional local browser OAuth demo listens on a random 127.0.0.1 port only when explicitly started, uses synthetic credentials in memory, and closes on completion, cancellation or expiry. It never accepts a real Sony callback or gives live permissions. The browser sign-in page does not connect the app.
- The source installer copies project files locally and creates a Start menu
  shortcut. It can be removed with the documented uninstaller.

Before adding live party voice, document the actual account-token storage,
what data is exchanged with Sony and other participants, microphone access,
network address exposure, deletion/revocation controls, and dependency
privacy policies. Do not publish a live build under this prototype policy.

A test-only unsigned portable bundle may include the Python and Tcl/Tk runtimes; it requires no installation or admin access. It does not bundle native audio experiments, SDL2 or live service credentials.

Contact: hello@squadock.cc. Do not send sensitive account information.
