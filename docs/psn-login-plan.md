# PSN login plan (research gate)

Status: local browser rehearsal implemented; live integration design only, updated 30 December 2026. SquadDock is an independent,
unofficial Windows prototype. Its current login and party backend are simulated;
nothing here is a supported Sony integration or permission to access PSN.
Update 31 December 2026: the `fix/psn-login-chiaki-parity` branch replaces the
mock sign-in with a research implementation of chiaki-ng's public Remote Play
OAuth flow as the app's actual sign-in (see
[psn-login-chiaki-parity.md](psn-login-chiaki-parity.md)). It stays behind the
release gate below: research scopes only, no party access, not Sony-approved,
not for shipped builds.

## What is verified

- Sony's [PS App support][ps-app] describes scanning the QR shown on a PS5
  sign-in screen with the mobile app (Settings > Sign in on PS5). That is a
  documented **console sign-in** flow, not a third-party desktop API.
- Sony supports [passkeys][passkey] for account sign-in on computers and mobile
  devices. A genuine Sony sign-in page may offer its own available
  authentication options; the provider/browser controls these. Do not assume
  that the PS App can scan a SquadDock QR, or that a successful account sign-in
  authorizes this application.
- Sony's [PC sign-in instructions][pc-sign-in] apply to eligible PlayStation
  games and their supported overlay. They do not establish a general-purpose
  PC Party API.
- [PlayStation Partners][partners] is the official developer/partner route.
  Sony's [onboarding guide][onboarding] describes registration approval and an
  agreement before access to development documentation/support. Neither source
  guarantees that a standalone social or voice client will be accepted.
- The [Greek PlayStation terms][terms] restrict unauthorized software,
  credential handling and reverse engineering, subject to applicable law.
  An open-source reference implementation or legitimately installed mobile
  application does not grant authorization to access the service.

No public Sony developer endpoint, third-party client registration, permitted
redirect, grant type, scope list or authorized Party Voice API for this
application was independently verified.

## Proposed experience (conditional on provider support)

1. **Sign in with PlayStation** opens the user's system browser to the Sony
   authorization page documented for our own approved integration. Never ask
   the user to enter a Sony password, passkey or two-factor code in SquadDock.
2. The normal native-app approach is authorization code with PKCE (S256) and
   the external browser, following [RFC 8252][native]. The deployed OAuth
   client registration and redirect must be explicitly permitted by Sony.
   A desktop application cannot safely keep a client secret; do not embed one.
   A loopback callback is a candidate only if approved by the provider.
3. **Scan a QR code** is an optional alternative only if Sony supports an
   appropriate device authorization flow for the registered client.
   [RFC 8628][device] describes a standard for this: a provider issues a
   verification address, short-lived device/user codes and polling interval.
   A QR can represent the provider-issued user verification address where
   allowed. Display the verification address/code and expiry, respect the
   provider polling interval and cancel on expiry or denial. Never generate a
   fake Sony/PS5 QR, reuse a console pairing code, or copy a cookie/token from
   a browser or another application. Without provider support, hide this option.
4. Sign-in success identifies the authenticated account via an authorized
   identity API. The user explicitly confirms that account. Connection
   to PSN, social features, messages, party membership and voice transport
   are distinct capability gates; a valid identity alone is insufficient.
   Enable each capability only when its permission and usage are verified.

## Required provider decisions before live implementation

- Is SquadDock eligible as an independent desktop social/voice client?
- Own client registration, grant type(s), authoritative authorization/token
  endpoints and approved redirect scheme/URI; no credentials borrowed from
  Sony mobile/console/game applications.
- Least privilege account identity and, separately, any approved friend,
  messaging, party discovery/join/leave and microphone/voice permissions.
- Supported voice/media transport, privacy and moderation requirements,
  age/account restrictions, service limits, token revocation and test environment.
- Terms, redistribution and branding review. Public open-source licenses
  govern source redistribution; they are not a PSN access agreement.

## Local engineering milestone (offline only)

The local-only browser rehearsal uses a temporary random loopback port and the existing synthetic OAuth exchange. Explicit approval in the default browser returns automatically; manual one-time paste is limited to the exact synthetic callback generated for that run. Cancel, denial and expiry terminate the mock. The local demo never asks for a real account or accepts a Sony URL.
No external traffic, real PSN requests or data from the proprietary APK.

- Model an explicit signed-out -> authorizing -> account confirmation ->
  connected state; handle denial, network error, cancel and retry explicitly.
- Bind every authorization attempt to a single random state and current
  attempt, check the exact callback origin and redirect, and reject mismatches,
  replay, unexpected errors and stale completions. A mock QR/device grant,
  if tested, must be visibly labelled **SIMULATED**, use local fixture data,
  expire and stop polling on cancel or denial.
- Separate account identity from granted capability state. Simulate invalid
  identity, missing permissions, expired session and switching accounts;
  disable party actions until their individual capabilities are available.
- When a live provider is later approved, store sensitive token material only
  in an appropriate Windows-protected credential store, never ordinary config,
  logs, screenshots or crash reports. Clear session state and cached credentials
  on sign-out; use the documented revocation flow when available. Do not
  persist voice or message content by default.
- Test success, stale callback after cancellation, state mismatch, duplicate
  callback, denied/expired device code, account switch, denied party permission,
  token expiry and sign-out, using only mocked provider responses. Test that
  no credentials or codes enter logs, process arguments, exported diagnostics
  or repository fixtures.

**Release gate:** do not ship a real PSN login button or QR, make live PSN
requests, or present the mock as a working client until Sony-approved client
registration/permissions, documented service integration and authorized
end-to-end testing have been verified.

[ps-app]: https://www.playstation.com/en-us/support/games/playstation-app-features/
[passkey]: https://www.playstation.com/en-gr/passkey/
[pc-sign-in]: https://www.playstation.com/en-ca/support/games/sign-in-pc/
[partners]: https://partners.playstation.net/
[onboarding]: https://sonyinteractive.com/en/news/blog/showing-your-game-to-playstation/
[terms]: https://www.playstation.com/el-gr/legal/terms-of-service/
[native]: https://www.rfc-editor.org/rfc/rfc8252
[device]: https://www.rfc-editor.org/rfc/rfc8628

The integration QA draft defines a fail-closed account, party membership, peer-voice and capture gate in pcpsparty/feature_gates.py. It exposes no enable switch. A later independently reviewed peer-provider implementation must establish provider authorization and handle capability enforcement before those features can be enabled. Completing the synthetic browser flow cannot alter the gate.
