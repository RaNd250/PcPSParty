// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Updates;
using Microsoft.Win32.SafeHandles;

namespace SquadDock.Windows.Desktop;

/// <summary>Concrete marker + all-session observation lease. The current draft
/// never advertises activation: Windows multi-session and real installer QA
/// are required before AtomicInstallerHandoffVerified can become true.</summary>
internal sealed class BetaWindowsMaintenanceLease : IBetaExecutionMaintenanceLease,IBetaExactHealthMaintenance
{
    private readonly BetaTransactionMaintenance _marker;
    private readonly BetaPipeProcessProof _helper;
    private readonly BetaAuthenticatedPipe.AcceptedVoluntaryExit _exit;
    private bool _disposed;
    public Guid TransactionId { get; }
    // Intentionally disabled until the actual Windows contention/UAC test passes.
    public bool AtomicInstallerHandoffVerified=>false;

    private BetaWindowsMaintenanceLease(Guid id,BetaTransactionMaintenance marker,BetaPipeProcessProof helper,
        BetaAuthenticatedPipe.AcceptedVoluntaryExit exit)
    { TransactionId=id; _marker=marker; _helper=helper; _exit=exit; }

    // Invoke immediately after accepted pipe exit, before any Stage mutation.
    // The returned held marker must remain the same object throughout the
    // transaction; never dispose/reacquire around journal or installer calls.
    // This factory is update-only. Recovery requires its own separate, fresh,
    // protected owner-consent capability and is deliberately not substituted.
    internal static BetaWindowsMaintenanceLease AcquireAfterAuthenticatedExit(Guid id,BetaAuthenticatedPipe.AcceptedVoluntaryExit exit)
    {
        if(id==Guid.Empty || !exit.Verify()) throw new UnauthorizedAccessException("No authenticated held voluntary exit.");
        var helper=BetaPipeProcessProof.HoldCurrent(BetaPipePeerRole.ElevatedInteractiveAdministrator);
        BetaTransactionMaintenance? marker=null;
        try
        {
            marker=BetaTransactionMaintenance.Acquire();
            var lease=new BetaWindowsMaintenanceLease(id,marker,helper,exit);
            if(!lease.VerifyImmediatelyBeforeInstaller()) throw new InvalidOperationException("Client, helper or ordinary maintenance state unavailable.");
            return lease;
        }
        catch { marker?.Dispose(); helper.Dispose(); throw; }
    }

    // Repeat actual identity, marker ACL, exact held process exit, then fresh
    // all-session snapshot. The local Running marker is a supplementary check;
    // cross-session processes are matched by basename, with no path exception.
    internal bool VerifyClientsExcluded()
        => !_disposed && _marker.VerifyOwned() && _exit.Verify() &&
           _helper.Verify(()=>checked((uint)Environment.ProcessId)) &&
           !BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Running") &&
           BetaAllSessionClientGuard.IsClear(checked((uint)Environment.ProcessId)) &&
           _marker.VerifyOwned();

    // Narrow exception: a held exact suspended health child, minted by the
    // normal token capability for the same accepted owner. No numeric PID
    // supplied by the caller; all other current and legacy clients deny.
    internal bool VerifyForExactHealthProcess(BetaPipeProcessProof.NormalHealthToken owner,SafeProcessHandle child)
    {
        try
        {
            if(_disposed||!_marker.VerifyOwned()||!_exit.MatchesOwner(owner)||
                !_helper.Verify(()=>checked((uint)Environment.ProcessId))||
                BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Running"))return false;
            return BetaAllSessionClientGuard.IsClearWithExactHealth(checked((uint)Environment.ProcessId),owner,child)&&_marker.VerifyOwned();
        }
        catch(Exception){return false;}
    }

    // Ordinary Inno may acquire its own lock after this check. This last local
    // check must NOT release the transaction marker. If the ordinary installer
    // wins, the owned installer must fail and journal requires inspection.
    internal bool VerifyImmediatelyBeforeInstaller()
        => VerifyClientsExcluded() && !BetaTransactionMaintenance.Active(BetaTransactionMaintenance.MachineInstallerMarker) &&
           !BetaTransactionMaintenance.Active(@"Global\SquadDock.Windows.Maintenance") &&
           !BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Maintenance");

    // During exact owned Inno process wait its lock may be present; this method
    // only verifies retained marker and no client/other helper, not process-tree
    // ownership. The executor must independently hold and monitor that tree.
    public Task<bool> VerifyOwnedAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(VerifyClientsExcluded());
    }
    bool IBetaExactHealthMaintenance.VerifyForExactHealthProcess(BetaPipeProcessProof.NormalHealthToken owner,Microsoft.Win32.SafeHandles.SafeProcessHandle child)=>VerifyForExactHealthProcess(owner,child);
    public ValueTask DisposeAsync()
    {
        if(!_disposed) { _disposed=true; _marker.Dispose(); _helper.Dispose(); _exit.Dispose(); }
        return ValueTask.CompletedTask;
    }
}
