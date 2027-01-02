# Disposable interactive external helper removal QA — never production

This project deliberately has no release/ordinary install dispatch. It qualifies
the separately reviewed manual host that removes the helper while the helper
itself is not running. It never uses a fabricated owner token, arbitrary process
name/PID, caller path, caller key, elevated generic shell, or simulated approval.
Default compiled trust is empty; it fails closed. Only an independently reviewed
disposable fixture with actual same-account ordinary UAC, actual dialogs and a
real enrolled fixture journal is eligible.

## Fixture-only package generation (no production change)

1. Generate the same ephemeral RSA-3072 fixture key as the app A/B/helper test.
   In the disposable build tree, replace `QaLifecycleTrust.cs` with its exact
   public SPKI (Base64 canonical DER), exact source commit (40 lowercase hex)
   and **empty** `ExpectedHostManifestSha256`. Never embed private material.
2. Publish `Squadock.Lifecycle.Qa.csproj` Release x64 self-contained folder (not
   single-file or bundle extraction). The distinct executable is
   `Squadock.QaLifecycleHost.exe`. No app/helper source artifact or release
   should include this test host. Include exact runtime/license files.
3. Build canonical UTF-8 LF `HELPER-FILES.SHA256` for the published external
   host folder: sorted ordinal relative paths with lowercase SHA256 + two
   spaces + path, no aliases, no index/manifest/signature entry. The manifest
   exact JSON fields are:
   ```json
   {"schema":1,"scope":"squadock-disposable-lifecycle-qa","source_commit":"<40 lowercase exact source commit>","inventory_sha256":"<64 lowercase inventory SHA256>","issued_utc":"2027-01-02T00:00:00Z","expires_utc":"2027-01-03T00:00:00Z"}
   ```
   Use actual UTC issuance/expiry, no future issuance and at most 7 days.
   Write exact bytes to `QA-LIFECYCLE-MANIFEST.json` and sign those bytes with
   the fixture RSA-PSS/SHA256 key into detached binary
   `QA-LIFECYCLE-MANIFEST.sig`. Review the whole host payload and independently
   communicate exact manifest SHA256. No download/feed metadata can supply pin.
4. Into the **fixture-only** normal helper build link `QaLifecycleClosure.cs`,
   `QaLifecyclePeerProof.cs`, `QaLifecycleProtocol.cs`,
   `QaLifecycleLauncher.cs` and generated `QaLifecycleTrust.cs` with the same
   public SPKI/source and **exact reviewed host manifest SHA256** compiled in.
   Add a fixed command dispatcher only to fixture helper Program, e.g.
   `if (args is ["--qa-remove-owned-helper"]) return QaLifecycleLauncher.RunNormalAsync(args).GetAwaiter().GetResult();`
   The normal helper must terminate immediately with the returned code. No
   modifications to production helper/app project or release package. Build
   normal fixture helper, its inventory and signed app A/B manifests after
   embedding the external manifest hash; this ordering has no self-hash cycle.
5. On the separate interactive disposable Windows VM, use the independently
   verified manual fixture provisioning procedure (ordinary UAC) to create the
   distinct fixed `%ProgramFiles%\Squadock-QA-LifecycleHost` directory and copy
   exact reviewed host closure, no existing root adopted/replaced. Admin/SYSTEM
   own and write, actual enrolled fixture owner may read/execute only, no broad
   write/owner/delete ACL or reparse/links. The normal launcher independently
   verifies exact signed manifested closure, native protected paths/ACLs and
   compiled reviewed manifest hash before asking for runas. Keep external host
   outside the helper/installer's lifecycle and never remove it automatically.

## Real acceptance after successful fixture enrollment/update/recovery

Use enrolled normal interactive fixture account (not elevated, not SYSTEM),
launch fixed installed fixture helper:

```powershell
& "$env:ProgramFiles\Squadock-Beta-Helper\Squadock.UpdateHelper.exe" --qa-remove-owned-helper
```

Manually inspect normal dialog (expected reviewed external manifest hash and
protected serial floor), authorize ordinary UAC with **same account**, inspect
second external elevated confirmation. The launcher checks actual returned
process handle, exact signed host closure, native image and primary token role,
same SID/session, and kernel pipe client PID. The elevated host checks its actual
fixed executable, protected signed host closure, fixture public pin against
protected anchor and owner, and actual normal helper kernel pipe server and
protected fixed image/token. Distinct QA magic/challenge binds exact protected
head and reviewed host manifest hash. The elevated host captures the authentic
normal helper token before accepted receipt, waits for clean EOF and actual
held normal helper exit zero, and releases its held helper image/closure handles
before removal. No arbitrary force-close. Actual external host remains pinned.

Actual `RemoveOwnedHelperAsync` acquires native marker, verifies owner/token and
all-session/installer exclusion, requires idle exact enrolled journal, verifies
owned closure, durably revokes consent, deletes only verified helper files and
empty exact directories. QA host reopens journal and authenticates exact retained
previous package using the compiled fixture pin, re-probes installed app closure,
checks identical floor/current owner and no pending, and verifies helper root
absent. PASS dialog is after these positive checks, not after request acceptance.
No app, user data, protected anchor, journal, retained package or serial floor is
deleted. Unexpected state, foreign handles, alternate credentials, denied UAC,
missing/changed closure, bad proof, pending transaction or refusal blocks. Do not
retry automatically. Keep protected residue for inspection; destroy only the
disposable VM when finished.

This does not qualify initial first-stage helper provisioning, public release,
production activation, general uninstaller integration, or external host removal.
Linux compile only proves linkage, not the interactive path.
