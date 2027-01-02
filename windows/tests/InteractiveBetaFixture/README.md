# Disposable interactive fixture — NOT FOR DISTRIBUTION

This isolated test build uses actual app/installer sources, actual Inno 6.7.4, and protected helper/runtime paths with a fresh **ephemeral fixture-only** RSA public key. It is not a public release, no GitHub tag or release exists for these identities, and URLs in signed manifests are canonical identity strings only. The QA app has no GUI/real PSN/network launch path and only explicit local headless commands. Production projects, key and activation remain disabled. Generated source is in a temporary git archive, not the repository checkout.

## Before touching the VM

1. Use a fresh, expendable native x64 Windows VM, take a snapshot, use one local split-token administrator account with normal UAC (no alternate credentials, no service/session-0, no disabling UAC or SmartScreen). Use no personal account, PSN credentials, production installation or data. Keep networking disabled during interactive test. **Never install this artifact onto a real user's PC.**
2. Review exact CI source SHA and transform hashes, SHA256 of the entire FIXTURE-SHA256SUMS.txt and ephemeral public-key.der fingerprint shown independently in the hosted CI job's log. Do not trust values obtained only from the download. The artifact has 14-day signed validity; expired fixture requires new builder run.
3. Extract the artifact to exact system-drive Squadock-Interactive-QA (usually C:\Squadock-Interactive-QA). Before manually launching fixture A, run the reviewed script with the same two independent fingerprints and -VerifyOnly to verify every hash and exact signature. No VM writes in that mode. An ordinary Windows UAC prompt is expected. Review the installer title containing NOT FOR DISTRIBUTION, version 2099.1.1.0, and canonical filename. Do not enable startup/launch checkboxes. No setup execution was performed on the hosted builder.
4. After A is installed, as same owner open ordinary elevated PowerShell 7 x64 and run the reviewed script from the extracted root:

       .\Prepare-DisposableVm.ps1 -ExpectedFingerprint '<CI log SPKI sha256>' -ExpectedSumsSha256 '<CI log checksum-list sha256>'

   The script refuses wrong VM/real installations/existing protected state; it stages baseline A in fixed Program Files sibling and the **fixture-only** protected per-build marker. It also manually stages the exact signed fixture helper inventory in its fixed sibling with BA/SY full and exact owner RX; this QA-only stage1 is not a production bootstrap route. It does not enroll journal.
5. The separate reviewed stage2 bootstrap must independently reverify that actual installed helper inventory and exact owner SID ACL, then authenticate normal app + actual elevated fixed helper and exact baseline, verify installed closure and normal-user health before creating initial journal/retention. Use actual protected bootstrap adapter; do not fabricate anchor/frames, manually write opt-in, or skip health. This is a separate remaining integration/QA gate. If any step fails or partially writes, restore clean snapshot; never repair or delete arbitrary evidence.

## Interactive acceptance after approved bootstrap

Run from the same **normal unelevated desktop**, not from elevated PowerShell. All commands are fixed and will refuse if QA gate or protected enrollment is missing.

- Use installed app's --qa-consent-enable / --qa-consent-disable for actual consent/UAC tests. Deny UAC and cancel second dialog; ensure no opt-in. Accept with explicit dialogs, confirm anchor changes once; disable and verify no update route.
- With opt-in confirmed, run installed app --qa-local-update. A fixed signed B payload is copied and verified from local fixture bytes with same normal coordinator and protected handoff; no HTTP/feed. Confirm each actual dialog and normal voluntary exit. Cancel earlier steps independently and verify no journal advancement or install. The fixture never launches live PSN or voice and does not prove live GUI/voice activity behavior.
- Observe actual Inno process and job descendants completion, exact installed B closure and normal-user --self-test / --self-test-native, protected serial floor and retained previous evidence. No force close, no forced restart, no UAC bypass. Failure/uncertain result must stay pending.
- Separate manual repair only from the installed helper's normal --manual-repair command with eligible pending journal and explicit two-dialog ordinary elevation. Confirm exact recorded previous package only. Successful recovery does not decrease serial floor.
- Test second Windows session with fixture app active, denied elevation, marker races, pending restart, and stale/tampered artifacts. Do not reuse the real app's data or bypass any refusal.

Record actual stdout/exit statuses, before/after journal/anchor revision and serial floor, app and helper closure hashes, ordinary UAC prompts and Inno logs. A hosted build is **not** evidence this interactive path succeeded. Restore the VM snapshot when finished. Do not publish, distribute, install elsewhere, or enable any production gate based only on package generation.
