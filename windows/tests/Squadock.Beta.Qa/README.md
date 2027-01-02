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
