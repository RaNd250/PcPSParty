# Privacy in the Squadock Windows public beta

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
- In Windows 2027.1.12.0, existing direct/group text conversations and their
  selected history are retained in a bounded, account-scoped memory cache across
  tab changes. The active visible chat refreshes its selected thread and list
  periodically; no refresh runs while hidden, minimized or on other tabs. Failed
  refreshes retain cached messages, with stale status; there is no automatic send
  retry, read receipt, conversation creation or inference from a voice-party ID.
  Sign-out/account change and exit clear the cache; drafts are not persisted to
  disk and no chat text or identifiers are written to history, diagnostics or
  recordings. Profile images use existing verified provider HTTPS URLs and a
  bounded account-lifetime memory cache, with initials if unavailable. Existing
  group text conversations may be unrelated to the current voice party.
- Bridge-only connections are selected by default. Clearing that option
  allows direct peer links that may expose network addresses.
- **Enable mic** can transmit microphone audio to the party. Use **Mute**
  or **Leave** to stop capture. Speaker mute only affects local output.
  Closing the Windows window can leave the party and capture active in
  the tray. Use **File → Exit** to quit.
- **Voice record** (WinUI client) is off by default. It requires a confirmed
  live party, a known participant roster, audible local party playback and an
  explicit confirmation that everyone has been informed and agrees. It records
  only the mixed incoming party PCM submitted to the existing playback buffer
  before local volume adjustment (not system audio, your microphone, or separately
  identified talkers). It never opens a microphone or starts transmission to make
  a recording. The app shows a visible recording indicator, tray tooltip and
  Stop recording control. A reported party or participant change, loss of party
  status, speaker mute/zero volume/stop or device error, sign-out, leave or closing
  or hiding the window via its X control stops the recording and finalizes
  accepted audio. A new recording always requires fresh confirmation. Files are
  standard WAV under the Windows Documents known folder, in
  `Sound recordings/Squadock_<timestamp>.wav`, with a suffix if needed to avoid
  overwriting. The app does not upload or automatically delete recordings;
  the Windows Documents folder may be redirected or synced by your OS settings.
  Delete recordings manually in File Explorer when no longer needed. Do not
  record unless every participant agrees; stop immediately if anyone withdraws
  consent. The client cannot verify remote agreement or detect a roster change
  before it receives an updated party status.
- The separate Windows-only local microphone test opens a Windows-selected
  recording input only after clicking Start in its visible dialog. It computes
  a scalar peak level from four short volatile PCM buffers; completed buffers
  are erased before reuse and on shutdown. No audio is written to a file,
  retained as a recording, played or transmitted. Input stops after 30 seconds,
  on closing, minimizing/hiding, exit or device failure.
  If closing the native device fails, the app exits; driver-owned memory is
  retained only until process termination to avoid releasing it while in use.
- In Windows 2027.1.7.0 QA, the Account screen may display the verified cached
  profile name and avatar from the signed-in session. An avatar request uses the
  existing HTTPS image-loading path; this profile display is not written to debug
  logs.
- **Launch Squadock with Windows** is optional and disabled by default. In the installed Windows client, explicitly enabling this setting (in Settings or the unchecked installer Finish option) registers its fixed executable command for the current Windows user; disabling removes only the exact app-owned entry. No account data is stored in this registry value. Starting at login does not itself enable microphone capture, sign in, or install an update.
- **Updates** in Settings checks public Windows release metadata (including
  betas) for this project's GitHub repository when requested and, from Windows
  2027.1.11.0, at startup by default. You can turn off startup checks in
  Settings; your opt-out is stored locally. GitHub receives ordinary HTTP
  connection metadata such as your IP address and app user-agent; no PSN
  session, account identifier or credentials are sent. The app can show a
  dismissible release notice; opening the release page requires a separate
  click. It does not automatically download or install any update.
- **About & support** offers an optional link to the public Buy Me a Coffee
  page. Only an explicit click opens the system browser; the app sends no
  PSN or session data, embeds no payment form and does not require donations
  to use any feature. The destination applies its own privacy and payment terms.
- **Debug diagnostics** is optional and off on each launch. Enabling it writes
  local timestamped operation results, coarse account/bridge/party state and
  sanitized error categories under %LOCALAPPDATA%\Squadock\Diagnostics.
  It does not record raw protocol payloads, tokens, cookies, headers, names/IDs,
  friend lists, messages, file paths or audio. The active log rotates before
  exceeding 10 MiB and retains at most three ZIP archives. Clear debug logs
  deletes these local records; there is no automatic upload. The separate
  local action history has its own clear control.
- The Windows x64 beta setup requests normal administrator approval for a
  machine-wide Program Files installation and creates a Start Menu shortcut and
  uninstall entry. The optional checked Finish launch starts the app only in a
  verified original normal-user context. The separate Launch with Windows
  choice is off by default and requires an explicit current-user opt-in; it
  does not run elevated or modify unrelated startup entries. Uninstall removes
  installed program files but preserves local settings, history, diagnostics
  and Documents recordings. This beta is unsigned; startup checks are read-only
  release notices and automatic installation is not enabled.

Squadock is an independent open-source project and is not affiliated with,
sponsored by or endorsed by Sony Interactive Entertainment. See the
[PlayStation privacy policy](https://www.playstation.com/legal/privacy-policy/).

Contact hello@squadock.cc. Do not send sensitive account information.
