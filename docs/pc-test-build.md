# PC test build (offline, unsigned)

One package supports simulated party and roster, text chat, optional controller and
overlay, tray, explicit microphone level test, and a 250 ms generated local speaker
tone. Neither microphone nor speaker starts automatically. Synthetic account flow
uses a local browser callback or exact one-time pasted loopback URL, then confirm
the demo account. Sign out or expire after 60 seconds. No credentials or real
account tokens are stored. Sony access remains disabled: no independently verified
SquadDock registration, redirect, token endpoint or Party Voice permissions exist.

The draft-only Windows job retains a short-lived unsigned artifact for testing,
not a public release or installer. It runs the existing fail-closed signing gate,
tests the actual frozen app, and includes output hashes. Do not disable system
security or install without reviewing the test build.
