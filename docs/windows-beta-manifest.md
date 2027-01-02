# Beta update manifest foundation (not activated)

The existing stable channel, schema 1 and Authenticode/pinned publisher gate are unchanged. The separate schema 2 verifier allows a **beta** installer without Authenticode to be staged only if its exact bytes are authenticated by the project's separately pinned release-manifest public key. It is not install-ready. No production key is enrolled, no executable is launched by this component, and automatic beta installation remains disabled.

## Trusted bootstrap and release process

- A one-time independently verified manual installer must contain the trusted RSA-3072 to RSA-8192 SubjectPublicKeyInfo in protected code. Never enroll or rotate keys from release metadata, the manifest itself, or a hash on the same release page. Keep the private key in separately protected signing infrastructure; never in this repository or logs. Key rotation needs an independently authenticated bootstrap/recovery plan.
- The signed UTF-8 manifest uses RSA-PSS/SHA-256 over the **exact** bytes. Detached signature is raw bytes, exactly one RSA signature. The manifest is limited to 8 KiB, signatures to 1 KiB, installer to 512 MiB. No unknown or duplicate fields or nested metadata are accepted.
- Published release identity must be immutable: release ID, exact prerelease tag, full verified source commit, numeric version and exact canonical installer name/location/size/SHA-256. A higher signed release serial plus a strictly higher installed version is required. The installed serial floor is supplied by a protected helper, not the public feed, and must survive upgrades. Reject replay, same-version reinstall or downgrade. Archive publication/serial assignment should be monotonic. The manifest is valid only between issued and expiry UTC with a maximum seven-day window; reissue signatures through the trusted signer if necessary.

## Exact schema (example placeholders, not a valid signature)

```json
{
  "schema": 2,
  "repository": "RaNd250/squadock",
  "channel": "beta",
  "platform": "windows",
  "architecture": "x64",
  "version": "2027.1.12.0",
  "tag": "v2027.1.12.0-beta.6",
  "release_id": 123,
  "serial": 24,
  "source_commit": "0123456789abcdef0123456789abcdef01234567",
  "issued_utc": "2027-01-02T13:00:00Z",
  "expires_utc": "2027-01-03T13:00:00Z",
  "asset": "Squadock-2027.1.12.0-Windows-x64-UNSIGNED-BETA-Setup.exe",
  "url": "https://github.com/RaNd250/squadock/releases/download/v2027.1.12.0-beta.6/Squadock-2027.1.12.0-Windows-x64-UNSIGNED-BETA-Setup.exe",
  "size": 1,
  "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
}
```

The caller resolves the actual exact source commit and release identity from the prerelease lookup (without trusting them until verified by this signature). `SignedBetaUpdate.Verify` authenticates and matches every field. `VerifyAndStageAsync` requires explicit opt-in and a fresh exclusive caller-owned stream. It validates response origin/redirects, size, actual staged SHA-256 and expiry, with bounded total time. Failure invalidates/discards the staging object. This code cannot provision a protected file path or guarantee caller handle ownership; do not treat stream verification alone as execution authorization.

For Program Files, a future fixed protected helper must independently verify the original signature, exact metadata, version and protected serial floor, copy using safe handles to an administrator-owned non-reparse staging object, reverify bytes, coordinate normal UAC approval, and refuse active sessions/maintenance. Never bypass Windows security or auto-run unsigned assets from a user-writable path. Signed stable channel remains a separate gate. Release and installation need disposable Windows smoke/failure tests, including independent helper revalidation and rollback protection, before enabling any automatic execution.
