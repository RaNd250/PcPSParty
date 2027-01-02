# Beta update manifest foundation (not activated)

The existing stable channel, schema 1 and Authenticode/pinned publisher gate are unchanged. The separate schema 2 verifier allows a **beta** installer without Authenticode to be staged only if its exact bytes are authenticated by the project's separately pinned release-manifest public key. It is not install-ready. No production key is enrolled, no executable is launched by this component, and automatic beta installation remains disabled.

## Trusted bootstrap and release process

- A one-time independently verified manual installer must contain the trusted RSA-3072 to RSA-8192 SubjectPublicKeyInfo in protected code. Never enroll or rotate keys from release metadata, the manifest itself, or a hash on the same release page. Keep the private key in separately protected signing infrastructure; never in this repository or logs. Key rotation needs an independently authenticated bootstrap/recovery plan.
- The signed UTF-8 manifest uses RSA-PSS/SHA-256 over the **exact** bytes. Detached signature is raw bytes, exactly one RSA signature. The manifest is limited to 8 KiB, signatures to 1 KiB, installer to 512 MiB. No unknown or duplicate fields or nested metadata are accepted.
- Published release identity must be immutable: release ID, exact prerelease tag, full verified source commit, numeric version and exact canonical installer name/location/size/SHA-256. A higher signed release serial plus a strictly higher installed version is required. The installed serial floor is supplied by a protected helper, not the public feed, and must survive upgrades. Reject replay, same-version reinstall or downgrade. Archive publication/serial assignment should be monotonic. The manifest is valid only between issued and expiry UTC with a maximum 180-day window. An immutable release cannot have a refreshed signature or expiry after publication: expired releases require manual verification/installation or a newly signed newer immutable release, not mutation.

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
  "expires_utc": "2027-07-01T13:00:00Z",
  "asset": "Squadock-2027.1.12.0-Windows-x64-UNSIGNED-BETA-Setup.exe",
  "url": "https://github.com/RaNd250/squadock/releases/download/v2027.1.12.0-beta.6/Squadock-2027.1.12.0-Windows-x64-UNSIGNED-BETA-Setup.exe",
  "size": 1,
  "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
}
```

The caller resolves the actual exact source commit and release identity from the prerelease lookup (without trusting them until verified by this signature). `SignedBetaUpdate.Verify` authenticates and matches every field. `VerifyAndStageAsync` requires explicit opt-in and a fresh exclusive caller-owned stream. It validates response origin/redirects, size, actual staged SHA-256 and expiry, with bounded total time. Failure invalidates/discards the staging object. This code cannot provision a protected file path or guarantee caller handle ownership; do not treat stream verification alone as execution authorization.

For Program Files, a future fixed protected helper must independently verify the original signature, exact metadata, version and protected serial floor, copy using safe handles to an administrator-owned non-reparse staging object, reverify bytes, coordinate normal UAC approval, and refuse active sessions/maintenance. Never bypass Windows security or auto-run unsigned assets from a user-writable path. Signed stable channel remains a separate gate. Release and installation need disposable Windows smoke/failure tests, including independent helper revalidation and rollback protection, before enabling any automatic execution.

## Offline signing utility

`scripts/sign-beta-manifest.py` is a Linux-only, Python 3/OpenSSL utility intended for an independently protected offline signing workstation, not an ordinary CI runner. It makes no network requests and never creates a key. An operator must independently verify the immutable release/tag/source commit and artifact bytes, record the next version/serial and prior trusted values in their protected release ledger, and separately record the previously enrolled SHA-256 fingerprint of the DER-encoded SubjectPublicKeyInfo. Merely trusting a descriptor downloaded alongside the installer is not sufficient. The descriptor JSON contains exactly `repository`, `channel`, `platform`, `architecture`, `version`, `tag`, `release_id`, `source_commit`, `asset`, `url`, `size`, `sha256` from the schema above, no extra or duplicate keys; version, size and digest are rechecked against the canonical local installer bytes. The tool cannot independently verify public GitHub state while offline; this is an explicit operator prerequisite.

Example invocation with placeholder values, assuming the operator has already independently verified the descriptor, previous release ledger, fingerprint, and installer:

```sh
python3 scripts/sign-beta-manifest.py \
  --descriptor /trusted-release-ledger/beta6.json \
  --installer /verified-artifacts/Squadock-2027.1.12.0-Windows-x64-UNSIGNED-BETA-Setup.exe \
  --private-key /protected-offline-storage/project-release-key.pem \
  --expected-key-fingerprint '<independently-enrolled-lowercase-64-hex-SPKI-fingerprint>' \
  --previous-version 2027.1.11.0 --previous-serial 23 --serial 24 \
  --issued-utc 2027-01-02T13:00:00Z --expires-utc 2027-07-01T13:00:00Z \
  --output /verified-artifacts/beta6-signed-manifest
```

The timestamp example is illustrative; provide current UTC values. The key must be owner-only (`0600`/`0400`), singly linked, regular and owned by the operator on a protected Linux filesystem. Prefer encrypted key storage and physical access controls; when the PEM is encrypted, add `--prompt-passphrase` at a local terminal. The passphrase goes to OpenSSL through standard input, not command arguments, environment variables, or logging. The tool passes the already opened private-key file descriptor, requires root-owned/non-group/world-writable `/usr/bin/openssl`, verifies the key fingerprint and RSA strength, signs exact manifest bytes with PSS SHA-256 (32-byte salt) and locally verifies it. It refuses to overwrite an existing output directory. Output consists of versioned `.update.json` and raw `.update.sig` plus local public-key SPKI DER/fingerprint. Only the manifest and detached signature are release assets; the public key's local copy is for independently authenticated bootstrap and verification, not feed-based enrollment. No private key data is emitted or logged. Keep the signer offline; do not copy private keys into CI, BuildVM, app bundles, artifacts or GitHub. An actual production bootstrap/key enrollment has not been performed.

`python3 scripts/test-sign-beta-manifest.py -v` tests this offline using an ephemeral temporary fixture key (cleaned up after testing), including PSS verification, exact-byte tamper rejection, invalid metadata and key permissions. The independent `BetaUpdatePreference` is default-off, requires a valid explicit marker **and** trusted bootstrap/helper readiness, and is separate from the existing public startup-check preference. It cannot confer execution trust; the protected helper must independently verify every update. No application UI connects this marker or verifier to automatic execution yet.
## Independent protected Windows staging foundation (not connected)

`ProtectedBetaStaging` accepts already-open caller bytes, not a local path, and re-verifies the exact signed manifest with the installed pinned key before copy. Its trusted install-state callback must read protected opt-in, installed version and monotonic serial floor; it must never accept these from the download request. It copies bounded bytes to a fresh separate exclusive read/write stream, rejects extra/truncated content, hashes the destination, re-reads protected state and verifies exact original signed bytes again (including expiry, release/tag/source, version and serial). No network call, install, or state write occurs.

The unwired Windows adapter `ProtectedBetaStage` is internal to the Windows code, requires an elevated native x64 admin/System token, obtains the actual local fixed-drive native Program Files path and pins directory ancestors using ordinary-directory handles with no delete sharing and final-path comparison. It conservatively rejects unexpected owners/write authorities on Program Files. A randomly named **create-new** candidate directory under that root and the **create-new** file receive separate atomic protected owner/DACLs granting only Administrators and SYSTEM full control. The FILE has its own protected admin/System owner and DACL, not just inherited permissions: a split-token user's individual owner SID must not acquire implicit WRITE_DAC. The adapter checks both descriptors on handles and rejects reparse/device/alias paths or a multi-link candidate file, holds its file handle exclusively plus directory handles, durably flushes the copy, hashes the destination again and independently re-verifies the signed bytes/current protected state immediately before returning a disposable staged result. Disposal deletes only its exact created file and empty directory, never recursively. A staged path is not a launch permit; no function executes it. If cleanup cannot complete, protected residue may remain for future authenticated recovery; there is no broad cleanup routine.

Remaining production gates: pin reviewed offline project public key in protected installed helper (no user/manifest key input); design authenticated bounded IPC/handle transfer from the same authorized normal user (no elevated opens of caller paths, no inherited handles or arbitrary command strings), protected machine-wide opt-in/serial state and transactional anti-replay journal, trusted install identity and exact file closure, all-session idle/maintenance ownership, normal user-approved UAC, failure and rollback recovery (including power loss), independent re-verification of signature/current state/hash after any handle handoff and before any execution, no forced exit/voice disruption, and actual Windows testing of ACL/path/handle ownership, reparse, hardlink, concurrent change, disk-full, interrupted cleanup/staging/installation and standard-user isolation. No package is downloaded or run by the adapter, nor is the adapter invoked by app startup or installer. The only Windows self-test exercises synthetic ACL descriptors without accessing the filesystem. Until those gates and signing enrollment are complete, public startup metadata checks remain the only live updater behavior; stable Authenticode gate is unchanged.

## Unprivileged discovery and staged download foundation (not activated)

`SignedBetaReleaseClient` takes only independently installed pinned SPKI bytes or `null` and requires both explicit opt-in and a trusted protected-state callback before network use. It performs a bounded anonymous GET to the exact public releases listing, considers only the highest canonical newer beta (no fallback to an older release if the highest candidate is incomplete), requires the GitHub release `immutable` flag and exact identity/URLs/positive IDs, and checks uploaded canonical asset names, sizes and GitHub `sha256:` digest metadata. It resolves the exact tag through the repository's Git ref API to a full commit (at most one annotated-tag dereference). A full SHA in advisory `target_commitish` must agree. Metadata API redirects are rejected; only the existing narrowly allowlisted GitHub release asset hosts may redirect bounded artifact requests. This intentionally cannot use legacy mutable releases with absent digest/immutable metadata. A future release must publish all three expected assets under the exact versioned names and seal the release immutably before client discovery.

The manifest and raw signature are downloaded and bounded first, their declared digests checked for consistency, then the pinned key verifies the exact signed manifest and all release/tag/commit/serial/version/expiry/asset fields. Only after this and signed installer digest agreement can `VerifyAndStageAsync` request the installer. Public metadata digest alone never establishes execution trust. The protected state is reread before installer staging and afterward, and the original signed bytes are reverified after staging. Failure invalidates/discards the caller-owned staging stream. The returned `StagedBetaRelease` contains the exact manifest/signature and identity for independent protected-helper revalidation; it is not an installation permit. No public key is fetched, no credentials or PSN data are sent, no retry/fallback happens, and no UI or automatic execution is connected to this component. Mock HTTP tests exercise this path offline.
## Bounded single-request update transfer (not connected)

`BetaUpdateTransfer` defines a bounded, single-frame protocol for sending only the original signed manifest, detached signature, canonical release identity and exact installer bytes from the verified unprivileged discovery/staging process to a future protected helper. A 32-byte random challenge correlates an authorized request; it is not peer authentication. Header fields have strict fixed widths and bounded lengths, canonical tag/source/installer identity is reconstructed without accepting any caller-supplied path, URL, command, key or credentials, and the protected helper must independently call `ProtectedBetaStaging` with installed pinned key and protected state before accepting any payload byte. The payload is exactly the signed-length frame with a correlated trailer; the authenticated connection is single-use, closed after the result, and never interprets extra bytes as commands. The helper rehashes the copied installer and checks expiry/serial/current state independently.

The frame codec does not instantiate named pipes, elevate, run an installer or close a client. Future Windows transfer requires both peers to verify the other's kernel-reported pipe process ID, exact installed executable path, held process identity, token/session and authorization (normal original user and verified elevated protected helper), restricted pipe ACL and no remote clients, first-instance/random name, bounded response status and cancellation. The challenge alone does not grant authorization. No elevated opens of caller-supplied file paths, inherited handles across UAC or command-line payload. If a valid transfer cannot be verified, discard the protected staging file and leave the installed app intact.

The offline tests exercise actual ephemeral RSA-PSS signature verification through the transfer frame into protected-copy revalidation and reject bad challenge, bounds, release identity, tampered/extra/truncated payload/trailer, and signature failure before payload reads. Actual Windows peer authentication/IPC, protected state/ACL, UAC, installer and rollback tests remain activation gates.
