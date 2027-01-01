# Frozen microphone lifecycle QA

The source and packaged clients share a synthetic microphone check. Run
`python -m pcpsparty --self-test-mic` or `SquadDock.exe --self-test-mic` with a
desktop display. The input is synthetic and the physical WinMM loader is blocked.
The test checks Start-only capture, visible level, explicit Stop, explicit restart,
and close on application exit. No real device, browser, network, account, voice
transport or recording is used. It does not imply live party chat readiness.
See the [Windows QA instructions](../packaging/windows/README.md) for packaging and signing gates.
