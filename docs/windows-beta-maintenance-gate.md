# Beta transaction maintenance gate (draft)

The helper creates a fixed Global kernel mutex existence marker, with an explicit
protected Administrators/SYSTEM full-access ACL; authenticated local callers have
READ_CONTROL and SYNCHRONIZE only. No mutex ownership or abandonment semantics are
used. Creation must be first-instance, non-inheritable, and its actual kernel
security descriptor is checked from the held handle. Existing, inaccessible,
wrong-type, or unverified objects cause refusal. Startup treats every open failure
except ERROR_FILE_NOT_FOUND as maintenance.

Normal app startup publishes its existing Running marker before querying the
transaction marker and original Inno global/local locks; any active marker
refuses UI and PSN startup. Helper must hold the new marker **before** its final
all-session process scan and until the entire exact installer tree has exited and
post-install journal/closure is verified. Already-running clients are never
closed. If an app starts concurrently after the scan it may briefly exist, but
must refuse UI before network initialization. Inno's unchanged all-session
process scan can conservatively reject that race.

Ordinary Inno itself still obtains its independent GlobalMachineMaintenance lock,
with no release/reacquire handoff. The helper must inspect that lock immediately
before execution and treat installer contention as failure/pending inspection;
an unrelated installer can still win its own lock. The transaction lock is not
evidence of exclusive installer arbitration. No retries, forced close, or
automatic recovery. No production installer or helper activation is introduced
by this marker. The helper's existing disabled policy remains.

Disposable elevated interactive Windows fixture (not a user's machine):

```powershell
$env:SQUADOCK_DISPOSABLE_MAINTENANCE_QA='1'
dotnet run --project windows/tests/Squadock.Maintenance.Qa -- --disposable-test
Remove-Item Env:SQUADOCK_DISPOSABLE_MAINTENANCE_QA
```

The fixture confirms actual kernel ACL, exclusive acquisition, separate process
observation, coexistence with the unchanged Inno mutex, wrong-object collision
and marker cleanup. It does not install or modify app files/registry. Same-session
child process checks are not a true alternate-user/session or UAC test. Those,
standard-user denied mutation, abnormal helper termination and unrelated
installer race remain activation gates. Run only on an isolated Windows VM;
fixed marker names deliberately match production.
