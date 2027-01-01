# Windows release updater (staging foundation, not enabled)
Squadock checks only the public GitHub Releases latest stable endpoint for RaNd250/squadock. It does not interpret release notes as instructions, contact arbitrary URLs, or execute downloaded code. Numeric versions follow YYYY.M.NNN.0 (canonical without leading zeros). An unsigned QA ZIP is never an update and no public signing key is currently provisioned.

The repository was renamed from the previous two-d spelling. Builds through 2027.1.8.0 intentionally do not follow metadata redirects and may report an update check error. Use the [canonical Releases page](https://github.com/RaNd250/squadock/releases) manually; 2027.1.9.0 and later use the canonical endpoint directly. Old repository aliases are not accepted as update asset or signed manifest identities. Existing published releases retain their original bytes and tags. The next one-d brand build requires exact `Squadock-` signed-asset names; the old unsigned Beta 3 client does not accept a differently named signed installer and can be upgraded manually.

## Publication contract
For stable tag v2027.1.10.0 (or canonical tag without v), publish exactly:
- Squadock-2027.1.10.0-Windows-x64-Setup.exe (Authenticode-signed installer)
- Squadock-2027.1.10.0-Windows-x64.update.json (UTF-8 JSON, exact signed bytes)
- Squadock-2027.1.10.0-Windows-x64.update.sig (binary RSA-PSS SHA-256 detached signature, RSA >=3072 bit release metadata key)

Manifest fields: schema=1, repository="RaNd250/squadock", version="2027.1.10.0", asset exact installer filename, size exact byte count, sha256 lowercase hex. Sign the manifest after signing the final installer. Never store the private signing key in the repository. Keep manifest signing trust separate from the GitHub account and embed only the public key in the application via a reviewed build. Use official signing (SignPath/Azure when approved); pin the expected signer certificate or dedicated signer key and enforce release verification.

## Check-only Windows 2027.1.7.0
Settings shows the installed version, Check for updates, and explicit opt-in for read-only startup checks. The preference is a local marker file; malformed or missing data defaults off. No PSN IDs/tokens, telemetry, release asset downloads or automatic installs. Synthetic QA uses a deterministic mock response, never GitHub. All UI statuses describe what the client knows; matching asset filenames do not certify a signature.

## UI/integration gates
- On settings/about, provide a manual Check for updates and optional periodic read-only checks with bounded retries; show version and explicit Download/Install at restart actions. No background download unless user chooses it.
- With no trusted metadata key and independently implemented Windows Authenticode verifier, display "Automatic installation unavailable: signing not configured". Do not expose a bypass. No unsigned QA asset downloaded.
- Implement IInstallerTrust on Windows using WinVerifyTrust with whole-file verification, publisher identity pin, chain trust/revocation, and embedded file/product version matching the signed manifest. Test with actual approved signing certificates, unknown publisher, tampered, revoked and unsigned files. Only then configure trust. Never accept a certificate supplied by release metadata.
- Supply an app-owned per-user protected staging root. Verify signature/hash/version again immediately before install. Staging alone performs no install, app shutdown, execution or modification.
- Restart path requires an explicit user-confirmed action and a signed installer designed for side-by-side installation, with previous healthy version retained, atomic switch, post-start health check and rollback. Never launch additional arguments from remote data; installer path is fixed in the verified staging result. Test interrupted download, disk-full, interrupted installation, rollback, locked files, current configuration/credentials preservation, architecture mismatch and actual Windows installer behavior. Do not silently downgrade.
- Until installer, signing and real Windows restart/rollback tests pass, this module remains an offline-tested staging foundation only.
