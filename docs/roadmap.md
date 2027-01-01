# SquadDock roadmap

The intended single Windows client is WinUI/C#. See [architecture and current capability limits](csharp-port.md) and [changelog](../CHANGELOG.md). The independently scoped Xbox-console prototype is deferred while Windows QA is prioritized.

## Discord (deferred; no implementation)

1. Evaluate an optional room invite link / Rich Presence using Discord's official developer interfaces, separate from the PlayStation party.
2. Consider an explicitly opt-in separate bot voice bridge only if both services' authorized interfaces permit it. Require participant consent, clear audio indicator/stop control, Discord DAVE compatibility where required, echo-loop prevention, moderation and privacy review. No access-token collection, hidden capture, account impersonation or automatic bridging.
3. No Discord SDK, bot, voice relay or UI is enabled by the Windows 2027.1.6.0 build. This is a future roadmap item only.
