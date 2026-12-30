# Privacy

This page describes the current offline SquadDock prototype, not a future
live service. No PlayStation account is needed for the current prototype.

- Demo rooms, participants and messages are simulated in memory. They are
  discarded when the process exits.
- No telemetry, advertising, analytics or statistics are transmitted by the
  prototype. It does not open a microphone or transmit voice.
- The optional controller reads local, user-selected controller input. The
  separate desktop overlay does not inject code into games or capture video.
- The PlayStation sign-in button opens the official account page in your
  browser only after you click it. Sign-in data is handled by that website;
  the app does not receive cookies, passwords or account tokens. See
  [PlayStation privacy policy](https://www.playstation.com/legal/privacy-policy/).
- The OAuth foundation uses synthetic, in-memory test credentials only.
- The source installer copies project files locally and creates a Start menu
  shortcut. It can be removed with the documented uninstaller.

Before adding live party voice, document the actual account-token storage,
what data is exchanged with Sony and other participants, microphone access,
network address exposure, deletion/revocation controls, and dependency
privacy policies. Do not publish a live build under this prototype policy.

Contact: hello@squadock.cc. Do not send sensitive account information.
