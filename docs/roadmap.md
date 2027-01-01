# SquadDock roadmap

SquadDock is an independent open-source project. The following items are planned work, not statements that any external platform feature is supported or approved.

## Desktop foundation

- Controller-friendly, resizable Windows party and conversation interface.
- Voice and device controls with honest connection, mute and activity states.
- Friends, direct conversations and calls where an authorized service interface supports them.
- Lightweight packaging, accessibility, and measured audio and performance quality.

## Future platform target: Xbox consoles

Bring SquadDock to **Xbox consoles themselves**, as an installed application running on the console rather than a Windows client for the Xbox network. The objective is the same SquadDock experience: controller-first party voice and conversations, with cross-platform communication only where the relevant providers authorize it.

Milestones:

1. Verify the supported Xbox console application runtime, SDK, developer program, distribution/store eligibility and certification requirements. Evaluate which current desktop modules can be shared and which need a platform-specific implementation; the existing desktop UI is not assumed to run on Xbox.
2. Prototype an offline, controller-first ten-foot interface designed for television viewing, readable focus/navigation, virtual keyboard entry, safe-area layouts, and accessible party and conversation states.
   *Progress note:* an offline UWP source skeleton (sample data only, no network or microphone capability) now lives in [`xbox/`](../xbox/README.md). Windows CI has built an unsigned x64 APPX; it has not been deployed or run on Xbox hardware.
3. Evaluate Xbox-compatible microphone, speaker, headset and controller APIs, audio lifecycle and background/suspend/resume behavior; measure latency and resource usage on actual console hardware before making quality claims.
4. Evaluate supported, documented service authentication and party/text/voice capabilities for any intended interoperable provider. A console release of SquadDock does not imply access to PlayStation Network or Xbox social/party APIs. Cross-platform PSN party-style functionality is conditional on authorized interfaces, consent, platform terms and verified interoperability. Do not copy private protocols, impersonate another client or use another application's credentials.
5. Produce a console-native test package only once platform tooling and permissions are established; complete privacy, safety, accessibility and platform review before any release.

**Status:** roadmap / feasibility work only. No Xbox build, store listing, live Xbox or PlayStation service support, or console certification has been established by this document.
