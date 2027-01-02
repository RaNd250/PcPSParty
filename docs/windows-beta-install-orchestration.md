# Verified beta installation/recovery orchestration — pure draft only

`BetaProtectedInstallOrchestrator` is an unwired, dependency-injected transaction policy. No production executor, `Process.Start`, shell, elevated entry point, process termination, installer invocation or OS side effect is implemented here. All tests use an in-memory protected journal model, fake package and maintenance leases and a synthetic executor. A completed synthetic result is not proof of installation or readiness. The production bootstrap remains disabled until independent helper enrollment, actual Windows IPC/UAC, protected bytes and package/installer gates, and complete idle/maintenance/recovery QA pass.

## Exact normal update path

1. Require the authenticated lease's explicit final intent, normal receipt, clean closure, held normal process exit and independently reverified post-exit state (`ExitObservedAndReverified`). Obtain separate fresh trusted local observations: same authorized owner and UAC, elevated protected enrolled helper with exact immutable protocol/closure pin, fixed registered app identity, no other client session/voice/capture/operation, no pending reboot, exact app-only package identity, independently reauthenticated and hashed retained prior installer plus historical signed metadata matching the exact current/recorded previous identity (not merely a previous journal record), and a proven atomic maintenance handoff. Retained prior recovery material is mandatory before Stage and must remain exact and verified through maintenance, execution and finalization. After durable Stage and maintenance acquisition, retain and independently reauthenticate the exact target installer and original signed metadata as the next current recovery material. Its retained-store identity must remain exact before BeginInstall, sealing, execution, installed verification and finalization; a transient stage copy or journal record is not sufficient. A missing target leaves the pending transaction for explicit inspection, never finalizes to an unrecoverable current installation. Unknown, absent or mismatched evidence blocks progress; no update is allowed while recovery material is unavailable. Neither credentials/claims from IPC nor a user preference confer authority.
2. Reverify exact current healthy installed closure and candidate package. No new or pending interrupted transaction is automatically resumed. Only after all clients are stopped, append and read back durable `Staged` journal and burn the candidate serial. Acquire transaction maintenance ownership and reverify latest package, current install and all-session idle checks. Append and read back durable `Installing` **before** preparing the execute-share-compatible sealed package lease. A failed/torn append or anchor, changed head, stale/changed package, lost maintenance or recheck failure cannot invoke the executor.
3. Reverify exact sealed artifact under held file/ancestor handles, maintenance ownership, helper/owner pin and idle/all-session gates, and exact journal head immediately before the injected executor. Real execution must independently enforce the same checks at its OS call boundary. The executor accepts only the opaque prepared package lease and immutable invocation identity (transaction, purpose, exact artifact), not caller executable paths, commands or parameters. The fixed app-only Inno flags are `/SP- /SILENT /NORESTART /NOCLOSEAPPLICATIONS /NOFORCECLOSEAPPLICATIONS /NORESTARTAPPLICATIONS /RESTARTEXITCODE=3010`. Silent is visible progress; user cancellation remains possible. No arbitrary `/DIR`, task, INF, shell or restart flags; no post-install app/login launch under the existing silent installer. Verify the signed package is the reviewed app-only installer, not the separate helper/bootstrap bundle. [Official Inno flag reference](https://jrsoftware.org/inno-setup/documentation/topic_setupcmdline.htm).
4. A zero exit code alone is insufficient. Verify exact launched process handle and the **entire** setup process tree has exited, matching transaction/package/purpose; nonzero, restart-required (including 3010) or unknown result leaves the journal pending. Independently validate exact installed closure, healthy app identity, all-session and maintenance gates, no pending restart before durably marking `VerifiedInstalled`, then independently probe/recheck again before durable `FinalizeInstalled`. Do not automatically restart the app or system. If final verification fails, preserve whatever durable phase was reached for explicit inspection.

If cancellation or ambiguity occurs after invocation may have begun, do not release maintenance or protected file ownership while the setup process state is unknown. The pure orchestrator retains those resource references and refuses further execution. Real helper supervision must retain process handles, maintenance exclusion and package read lease until independent process completion/owner recovery inspection; this lifecycle is not implemented. Cancellation before invocation cannot launch anything. Never automatically retry a failed or unconfirmed install.

## Maintenance handoff is an activation blocker

The existing app checks `Global\\SquadDock.Windows.MachineMaintenance`, and existing Inno itself acquires that marker and refuses if it already exists. Holding that same marker in the helper through installation would cause the installer to refuse; releasing it before Inno acquisition creates a race and is not acceptable. The proposed future solution is a **separate protected transaction-maintenance gate** that all app starts and consent/maintenance checks honor throughout the helper transaction while unmodified ordinary Inno independently acquires its existing MachineMaintenance marker and enforces its all-session guard. The transaction gate must be protected against untrusted creation/tampering, bound to exact durable transaction, held through verified completion or safe inspection, and tested in disposable Windows multi-session race, ACL, lock-loss, stale marker, simultaneous installer, process tree and crash/abort fixtures. Do not weaken existing Inno guards, close applications forcibly, or release a guard to create a temporary gap. The real runtime `AtomicInstallerMaintenanceHandoffVerified` must remain false until that implementation is proven.

## Explicit historical recovery only

Recovery requires a **new explicit same-owner recovery consent** and fresh independent UAC/identity/idle/maintenance proof, the exact pending transaction in Installing or VerifiedInstalled phase, and the exact retained previous authenticated package. Reverify historical original signed manifest/signature and retained installer hash against the protected previous identity; an arbitrary expired release or version is never accepted. Append and read back durable `RollbackRecovery` before sealing the exact previous package and invoking the same fixed app-only installer policy. Independently verify the previous closure and health after the exact process tree exits, then durably mark/finalize recovery with another fresh check. The burned serial floor never decreases. A failed or interrupted recovery leaves its journal phase pending for explicit inspection; no automatic retry/downgrade, no recovery from finalized history. Exact retained previous-package storage/sealing and real recovery execution remain unimplemented/unwired; do not activate or advertise them.

### Manual recovery intent (pure draft)

The recovery orchestration entry point no longer accepts a transaction ID and
generic confirmation boolean. It expects a one-shot in-process capability
minted only by the separate manual intent ceremony, bound to the exact protected
pending journal head and current authorized normal owner. A fixed-length
`SRM2` challenge-correlated protocol has only ConfirmExactPrevious, Accepted,
Rejected, FinalReceipt, and Abort. No caller path, artifact, version, transaction
or privilege is transmitted. The trusted elevated helper derives the exact
previous package from the protected pending transaction. Wrong owner, different
held PID/session, inconclusive fresh user confirmation/UAC, unverified protected
repair client/helper, stale head, skipped or repeated frame, missing final ACK
receipt, non-clean EOF, nonzero/unobserved actual held repair process exit, or
unknown remaining client sessions prevents minting. Ceremony lifetime is two
minutes; the minted consent expires after thirty seconds and is consumed once
against the actual live protected journal head, even if later gates fail.
Runtime still independently checks the recovery owner, current retention,
maintenance, exact package, and health. A new explicit ceremony is needed for
any permitted subsequent attempt. There is no automatic retry/downgrade.

A broken application may not run or pass its ordinary installed-image proof; a
separately protected enrolled normal-user repair client/UI (distributed through
the trusted manual bootstrap, pinned alongside the helper) is required.
The normal repair UI must clearly display the actual protected pending recovery
choice, verify the same interactive owner, obtain a fresh explicit confirmation
and same-account UAC, then voluntarily exit; independently held kernel process
and token proof, fixed authenticated local channel, bounded exact frame/EOF
handling, all-session exclusion and headless-only health still require real
Windows/UAC testing. This pure ceremony/codec does not create that executable,
authorize by reading a claimed IPC flag, launch/elevate anything, or activate
recovery. Never suggest the existing damaged app itself is sufficient.

### Separate enrolled repair identity boundary (draft)

The existing protected sibling helper bundle can also serve as the future normal
manual repair executable, under a distinct unelevated interactive role (same
fixed executable, protected files and canonical registry location). Normal
app update IPC cannot accept a repair correlation; manual recovery has a
separate fixed pipe namespace. Repair health token capture and held-process
exit APIs are separate from update APIs. A future normal repair dispatch may
read only its ACL-bound HKLM owner anchor and independently rehash the enrolled
helper closure. A fixed default-No confirmation dialog, with no supplied
installer path/version, binds the explicit user action to that unchanged pending
anchor. The frame challenge hashes the random repair correlation and exact
protected head; the elevated helper independently reads the whole journal and
must derive the same challenge, so stale approval cannot transfer to another
head. No protected transaction details are supplied by IPC.

The elevated repair admission adapter holds actual expected normal peer and
current helper, verifies exact role/image/owner/session/closure and full eligible
pending journal. It is intentionally **reject-only**. Same-user elevation/TOKEN
role does not by itself prove a fresh user-approved runas launch. A fixed
interactive launcher with actual process-handle provenance and Windows UAC/
normal repair QA is still needed before the positive final-receipt/exit
ceremony can transfer the typed recovery consent and health capability. The
helper Program remains disabled, and these APIs do not invoke UAC, execute an
installer or claim repair availability. Registration damage or missing enrolled
helper/anchor also blocks automated repair; the owner must use the trusted
manual bootstrap/recovery package in those cases.

### Fixed runas and two explicit owner confirmations (still disabled)

The positive ceremony now has a fixed normal repair launcher that calls
Windows ShellExecute runas only for the already pinned helper executable and
canonical repair correlation. Its normal endpoint validates the actual process
handle returned by that launch against the kernel pipe client PID, same SID/
session and exact elevated helper identity. Elevated repair dispatch may connect
to the separate pipe, first verify its kernel server PID against strict parsed
correlation, then hold limited query/synchronize rights to that kernel-reported
process and independently verify the exact normal enrolled repair identity and
endpoint continuity. It never opens a numeric commandline PID alone.

After the protected pending head and both exact roles are verified, a second
fixed default-No elevated local dialog identifies the previous authenticated
version from the protected journal and requests explicit manual recovery
authorization. Both actual dialogs, fixed runas route and same-owner proof are
necessary. This does not claim Windows showed a UAC consent prompt: policy can
suppress it. On acceptance, capture only the existing fixed normal-user health
capability, exchange correlated acceptance/receipt, require clean EOF and the
actual held normal repair process exit code zero, recheck full protected head
and all-session client exclusion. Only then return a typed single-use recovery
consent and held exited peer/health capability. Abort/timeout/denial produces no
capability. No force close, retry or automatic downgrade.

BetaManualRepairActivation.Enabled is hard false, helper Program does not
dispatch either role, and no production key/bootstrap has been enrolled. These
are compile-only paths until real interactive same-user runas/repair/health and
multi-session tests demonstrate their positive and fail-closed behavior.
