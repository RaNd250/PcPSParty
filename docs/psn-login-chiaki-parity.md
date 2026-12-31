# PSN sign-in — chiaki-ng parity (research branch)

Status: research implementation on `fix/psn-login-chiaki-parity` (based on `feature/party-ui`),
updated 31 December 2026. This documents `pcpsparty/psn.py` and the "PSN sign-in (research)"
controls in the Tk GUI — the app's actual sign-in, replacing the earlier mock/browser-demo
placeholder (the superseded `feature/psn-login-chiaki-parity` PR branch is retired).
It does **not** lift the release gate in [psn-login-plan.md](psn-login-plan.md): nothing here is a
Sony-approved integration, and no shipped build may enable it until that gate is satisfied.

## What it mirrors

The implementation is a faithful port of chiaki-ng's PSN login (chiaki-ng is AGPL-3.0; the
mirrored files are `gui/include/psnaccountid.h`, `gui/src/psnaccountid.cpp`, `gui/src/psntoken.cpp`
and `QmlBackend::psnLoginUrl` / `QmlBackend::initPsnAuth` / `QmlBackend::refreshAuth` in
https://github.com/chiaki-ng/chiaki-ng):

| Step | chiaki-ng | SquadDock parity |
| --- | --- | --- |
| Authorize URL | `PSNAuth::LOGIN_URL` + random hole-punch `duid` (`0000000700410080` + 16 random bytes, hex) | `psn.build_login_url()` |
| Client identity | Remote Play `client_id`/`client_secret` constants in `PSNAuth` | same public constants in `pcpsparty/psn.py` |
| Scopes | `psn:clientapp referenceDataService:countryConfig.read pushNotification:webSocket.desktop.connect sessionManager:remotePlaySession.system.update` | identical list |
| Browser handoff | `QDesktopServices::openUrl`; user signs in with Sony | `webbrowser.open`; same |
| Code capture | User copies the final `https://remoteplay.dl.playstation.net/remoteplay/redirect?code=...` URL and pastes it back (`initPsnAuth`) | "Paste PSN redirect URL" dialog, same validation intent |
| Token exchange | POST `https://auth.api.sonyentertainmentnetwork.com/2.0/oauth/token`, HTTP Basic client auth, `grant_type=authorization_code` (no PKCE, no `state` — same as chiaki-ng) | `PsnLogin.complete_login()` |
| Account ID | `user_id` fetched from `TOKEN_URL/<access_token>`, encoded as 8 little-endian bytes, base64 | `account_id_from_user_id()`, identical vectors |
| Refresh | POST `grant_type=refresh_token` (`PSNToken::RefreshPsnToken`) | `PsnLogin.refresh()` |
| Storage | Qt `Settings` | memory only; `sign_out()` clears everything (stricter than chiaki-ng) |

Deliberate differences from chiaki-ng, all defensive: HTTPS-only transport pinned to
`auth.api.sonyentertainmentnetwork.com`, sanitized error messages (no codes/tokens/URLs),
injectable transport so tests run fully offline, no token persistence, and an explicit
user confirmation before the browser opens.

## What this does NOT give you

- **No party access.** The scopes above are Remote Play scopes (session manager, desktop
  push websocket, country config). chiaki-ng uses this token for Remote Play relay/hole-punch
  sessions, not party voice or text. PS Party remains unimplemented; there is no sanctioned
  PSN party API.
- **No sanctioned integration.** The `client_id`/`client_secret` are issued to Sony's Remote
  Play client and are reproduced here only because chiaki-ng publishes them. Using them from
  a non-Sony client may violate Sony's terms and can expose the signing-in account to
  enforcement or token revocation. The user signs in with their own Sony account in Sony's
  own page; SquadDock never sees passwords.
- **No shipped feature.** Per the release gate in `psn-login-plan.md`, a real PSN login
  button must not ship until provider registration/permissions are verified. This branch is
  the research artifact that gate refers to.

## Security properties

- Tokens, refresh tokens and authorization codes exist in memory only; never written to
  disk, logs, clipboard (except the pre-auth login URL fallback), exported diagnostics or
  fixtures.
- Error messages carry at most a short lowercase OAuth error code from Sony.
- The default transport refuses any URL that is not HTTPS to the single Sony auth authority;
  the session builds its URLs from module constants.
- Tests (`tests/test_psn_login.py`, plus the Windows-only Tk lifecycle test
  `tests/test_windows_gui_psn.py`) run entirely against a fake transport; no test
  contacts Sony.

## Running

```
python -m unittest discover -s tests -v   # offline, includes test_psn_login
python -m pcpsparty                       # GUI: "PlayStation account" section
```