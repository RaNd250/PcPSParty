# WinUI verified beta lifecycle (draft)

Current compiled trusted key is empty; the synthetic QA GUI is explicitly
excluded. No beta network request, UI prompt, consent bridge or launch occurs.
Stable public release notices and Launch with Windows remain separate.

In an enrolled future build, protected discovery readiness is obtained on a
worker, not assumed from local preference. Explicit opt-in runs the protected
consent adapter and requires fresh protected readback before setting the local
marker. Opt-out sets local false and cancels/disposes immediately; failed
protected revocation is reported rather than pretending it succeeded. A stale
local marker cannot override durable protected opt-out.

A dispatcher-owned immutable observation is published from actual account/party
status, confirmed poll freshness, matching signed-in state and current session,
known explicit null/left party, no pending voice/record capture or recording
finalization, user operations/dialogs/draft text, visible non-minimized window.
Missing/ambiguous state is not idle. Ordinary read-only polling keeps these facts
fresh while staging; final exit requires all in-flight reads complete. Background
signed runtime consumes only the immutable snapshot and independently verifies
installed path, owner, protected enrollment and machine-wide activity. One
automatic check/stage attempt per enabled session, no auto retry after activity
or denial. Missing key/opt-out never initiates this path.

Verified candidate appears in Settings with a user-facing Install button. An
explicit default-Cancel dialog requests Windows approval; a second distinct
default-Cancel dialog requests app-owned voluntary exit only after protected
handoff readiness. Any unsafe state, opt-out, hidden/minimized window, changed
account/session, close, recording/capture or operation cancels/aborts, never
force-closes voice. Before final exit, stop scheduling reads, wait briefly for
already pending reads without cancelling sends, freeze normal input and recheck
all states. Keep the final live idle observation valid while disposing the
coordinator after its affirmative final receipt, then ordinary Window.Close
only if still idle. If local state changed after receipt, stay open at least
through the helper's bounded exit window instead of accidentally authorizing
installation via an unrelated close. A failed gate does not auto retry.

Pure policy tests cover missing/busy/stale/changed local facts and explicitly
ensure GUI does not claim protected machine authority. Actual enrolled WinUI/
UAC/installer/normal-user health test and production trust bootstrap remain
required; the current draft does not advertise or activate automatic installation.
