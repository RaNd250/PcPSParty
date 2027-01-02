# Disposable native Windows beta updater QA

This **test project is not a distributable helper or installer**. It links the exact production journal, anchor, ACL and staging adapters plus Core, creates only an ephemeral RSA-3072 key, and authenticates a freshly built self-contained **inert** test executable. The fixture has no install, app, PSN or registry actions. No external executable is downloaded or run, no production key or live machine enrollment is permitted.

Run on a fresh GitHub-hosted x64 Windows runner with .NET 8 and elevated native token:

```yaml
- name: Disposable native beta updater QA
  shell: pwsh
  env:
    SQUADOCK_DISPOSABLE_BETA_QA: '1'
  run: ./windows/tests/Squadock.Beta.Qa/Run-DisposableWindowsQa.ps1
```

No arbitrary path or arguments are accepted. Both script and harness require GitHub-hosted runner environment and explicit opt-in. The production adapters use fixed Program Files and HKLM locations, so QA checks positive absence of the app, helper, journal, stages and anchor first, creates the exact registry key/dir with native create-new disposition, and refuses pre-existing data. A fake enrollment is restricted to that disposable VM and does not activate the application. Cleanup validates owned canonical file names, exact bytes and ACL before nonrecursive deletion; unknown residue stays on the disposable VM and fails QA. Test logs list checks, never private signing material.

Tests exercise:
- Native exact ACL/owner creation/verification, initial canonical journal and anchor, exclusive writer lock and durable append/reopen.
- Actual restricted-token impersonation (Administrators group deny-only, privileges disabled): enrolled owner reads only anchor; registry mutation and protected journal/stage access fail.
- Ephemeral RSA-PSS signature, exact fixture copy and hash; changed signed manifest and installer rejected.
- Committed staged/Installing journal, burned serial, retained read lease, blocked overwrite/delete and exact original verified payload.
- Actual Windows loader compatibility launching only the inert fixture from the sealed path while retaining the read handle; exit 0 and fresh revalidation, exact staged file cleanup.
- Replayed anchor with newer journal frames fails closed; restored fixture state remains interrupted on reopen.

The inert loader check is not a real Inno install, producer trust enrollment, UAC/de-elevation, process tree execution/containment, recovery, or installed closure/health qualification. Linux compile checks only C# linking and guard refusal. Only a green disposable native Windows run proves these checks; do not treat source presence as a successful run. Do not execute on Legion or any user machine.

## Native execution job cases

The normal case additionally links the actual suspended-process/job executor.
The inert fixture accepts only its exact fixed invocation flags and creates one
fixed self-child which exits later than the root. The harness independently
observes/pins both exact image-path processes and requires the executor to report
full job drain before releasing the package. No production friend assembly,
arbitrary flags or caller-selected process path are added.

Run the independent post-resume cancellation case **on a separate fresh GitHub-hosted
VM**, using the same step plus `SQUADOCK_DISPOSABLE_BETA_QA_CASE: cancel`. It waits
for both inert processes to be observed, cancels observation (not execution), and
requires unknown completion + retained package/maintenance + denied deletion.
Both captured inert handles must exit naturally; no forced terminate. The
protected fixture journal and stage are deliberately retained when the QA process
exits; only disposable VM teardown removes them. Do not run both cases on the same
hosted job, and never run cancellation QA on a user/developer PC. The execution
boundary/maintenance observations here remain synthetic; this does not prove
actual Inno operation, real maintenance handoff or production enrollment.

## Exact retained recovery on disposable host

The normal case creates two independently verified and RSA-PSS-signed identities
for inert fixture bytes (prior serial 23/version 2027.1.11.0 and target serial 24/
version 2027.1.12.0). The actual retained store creates the fixed protected root,
install and serial directories with exact manifest/signature/installer files.
Prior evidence while idle is non-executable. One byte of the known owned
manifest is deliberately changed, verified rejected and restored with the same
file identity; lease denies delete/write/rename. During Staged, the target
retained copy and old previous evidence remain distinct. The normal protected
update ownership adapter seals the stage; the real executor runs inert tree.

The harness deliberately leaves the resulting install journal interrupted and
reopens it. Only explicit authenticated prior material authorizes the separate
recovery transition and exact protected recovery lease. The actual executor
runs the inert prior tree. Synthetic closure/health observations (no app was
installed) finalize the recovery; the old current remains and burned serial 24
cannot replay. A finalized recovery cannot be invoked again. Exact owned retained
tree cleanup validates file/directory identity, ACL, expected paths and content
and deletes only those known files/empty directories; unexpected residue blocks
cleanup. Cancellation case still runs on a separate fresh disposable host and
never reaches recovery or cleanup.

The QA prints only the disposable host SOFTWARE parent's and newly created exact
fixture anchor's observed ACL owner/control/SDDL and ACE masks. Parent and anchor
policies are evaluated independently. A real broad/untrusted parent or incorrect
fixture key ACL is a fail-closed native qualification blocker, not a reason to
rewrite SOFTWARE ACLs or weaken production trust.
