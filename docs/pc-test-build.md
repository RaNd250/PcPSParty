# PC test build (unsigned)

The Windows x64 research package includes the native party bridge. See
[Windows QA instructions](../packaging/windows/README.md), the
[desktop guide](desktop-ui.md) and [privacy notes](privacy.md).

For offline checks run the unit suite, --self-test, --self-test-window,
--self-test-mic and --self-test-party-audio. The window and synthetic
microphone checks need a desktop display. Leave sign-in untouched.
Synthetic checks cannot establish live connectivity or audio quality.

The Windows QA job retains a short-lived unsigned artifact for testing,
not a public release or installer. It runs the existing fail-closed signing gate,
tests the actual frozen app, and includes output hashes. Do not disable system
security or install without reviewing the test build.
