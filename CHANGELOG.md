# SquadDock changelog

## 2027.1.7.0 — Windows QA (draft, unsigned)

- Account displays cached signed-in PSN identity and available avatar, with a truthful fallback if the bridge lacks profile details. Following successful approval initiated in the app, Party & Friends opens once.

- Optional per-session debug diagnostics (default off) record typed local action outcomes, bridge/account/party state changes and sanitized errors. Rotate the active JSON-lines log before 10 MiB and retain at most three ZIP archives; manual clear and no uploads.
- Settings offers a read-only GitHub stable release check and optional local startup check, disabled by default. No PSN data is sent and no installer is downloaded or run.
- Update staging foundation requires an independently signed manifest, verified installer hash, pinned publisher/Authenticode trust and explicit consent. Installation remains disabled pending signing and Windows restart/rollback QA.

## 2027.1.6.0 — Windows QA (draft, unsigned)

- Current party and participant roster share one card, with voice controls alongside at wide widths and stacked at compact widths. Original navy/gray colors, system light/dark support and clearer mic/speaking states.
- Party playback opens unmuted once after an explicit successful create, join or accepted party invitation and a confirmed live status. Mic capture still requires a separate explicit choice. Manual stop/mute and disconnect are respected. Whole-party local playback volume is adjustable.
- Member actions include copying the existing PSN online ID and truthful provider-reported mic status. No invented provider profile links, aliases, party name/rename, or individual local mute/volume: these are not exposed by the current pinned bridge.
- App-owned acrylic roster overlay with adjustable background tint and highlighted speaking members; Windows can fall back to solid color. No game injection or exclusive fullscreen guarantee.
- Settings includes latest 200 local action/result history entries with timestamps and explicit clear. Only typed action/result/count fields are stored; no account or party IDs, friend names, tokens, messages or voice.
- The already working native login/invite/voice implementation is unchanged. User live verification of this new build is still required; no release or signing.

## 2027.1.5.0 — Windows QA

- Fixed the pinned native legacy malformed status output at the C# boundary, confirmed party ID/gating, explicit multi-select friend invitations, and responsive Party & Friends layout.
- User subsequently verified real PSN login, creating a party, sending an invitation, the other participant joining and talking, receiving an invitation, joining that party and talking. This is a user live test, not an automated live service test.
- Avatar URLs are used only if provided by the bridge and validated; initials/online ID are fallback when unavailable. Actual provider avatar availability was not confirmed.

Session material remains in memory. Restart persistence, expiry-aware renewal and reauthentication are pending a supported session persistence/renewal interface in the existing bridge. The app is independent and unofficial.
