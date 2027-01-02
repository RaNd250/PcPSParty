# Squadock roadmap

The intended single Windows client is WinUI/C#. See [architecture and current capability limits](csharp-port.md) and [changelog](../CHANGELOG.md). The independently scoped Xbox-console prototype is deferred while Windows QA is prioritized.

## macOS (Apple Silicon development beta/preview)

The ARM64/macOS 15+ development foundation is in [draft PR #33](https://github.com/RaNd250/squadock/pull/33). The [CI run](https://github.com/RaNd250/squadock/actions/runs/53241888909) passed shared managed tests, native offline tests and relocated app-bundle diagnostics. The macOS preview is not a public download and does not yet support live PSN login, chat or party voice.

Outstanding before a public macOS beta: secure PSN/voice transport, physical Apple Silicon QA, native device and account tests, distribution-license review, Developer ID signing and notarization. Keep Windows releases independent.

## Discord (deferred; no implementation)

1. Evaluate an optional room invite link / Rich Presence using Discord's official developer interfaces, separate from the PlayStation party.
2. Consider an explicitly opt-in separate bot voice bridge only if both services' authorized interfaces permit it. Require participant consent, clear audio indicator/stop control, Discord DAVE compatibility where required, echo-loop prevention, moderation and privacy review. No access-token collection, hidden capture, account impersonation or automatic bridging.
3. No Discord SDK, bot, voice relay or UI is enabled by the Windows 2027.1.6.0 build. This is a future roadmap item only.
