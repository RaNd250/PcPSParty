# Frozen microphone lifecycle QA

This draft stacks the existing offline prototype (PRs #7, #8 and #9) and verifies
the same microphone diagnostic entry through the packaged executable. Run
`python -m pcpsparty --self-test-mic` or `SquadDock.exe --self-test-mic` with a
desktop display. The input is synthetic and the physical WinMM loader is blocked.
The test checks Start-only capture, visible level, explicit Stop, mute and unmute,
and close on application exit. No real device, browser, network, account, voice
transport or recording is used. It does not imply live party chat readiness.
The runner creates a temporary unsigned QA build, checks it, rejects it through
the signing gate, and does not upload or release it.
