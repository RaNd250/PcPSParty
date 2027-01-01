# Privacy in the Windows research build

The native bridge can contact PSN. Offline tests need no account.

- **Sign in (code)** starts phone approval. Keep the code and approval URL
  private. Copy code places the code on the system clipboard. Opening the
  link can put it in browser history or on the clipboard if opening fails.
  Sign-out and exit clear the app session. They cannot clear external
  browser or clipboard history.
- Friends and invitations refresh automatically while signed in. Names,
  presence, games and invitations are displayed from bridge data. The app
  requests party member avatars over HTTPS from URLs supplied by the
  friends list and caches them in memory. The optional overlay can expose
  names, avatars, party ID and microphone state over other windows.
- Bridge-only connections are selected by default. Clearing that option
  allows direct peer links that may expose network addresses.
- **Enable mic** can transmit microphone audio to the party. Use **Mute**
  or **Leave** to stop capture. Speaker mute only affects local output.
  Closing the Windows window can leave the party and capture active in
  the tray. Use **File → Exit** to quit.
- The separate Windows-only local microphone test opens a Windows-selected
  recording input only after clicking Start in its visible dialog. It computes
  a scalar peak level from four short volatile PCM buffers; completed buffers
  are erased before reuse and on shutdown. No audio is written to a file,
  retained as a recording, played or transmitted. Input stops after 30 seconds,
  on closing, minimizing/hiding, exit or device failure.
  If closing the native device fails, the app exits; driver-owned memory is
  retained only until process termination to avoid releasing it while in use.
- The source installer copies project files locally and creates a Start menu
  shortcut. It can be removed with the documented uninstaller.

This research build has no Sony endorsement. See the
[PlayStation privacy policy](https://www.playstation.com/legal/privacy-policy/).
Review network exposure, deletion, revocation and dependency policies before
any public distribution.

Contact hello@squadock.cc. Do not send sensitive account information.
