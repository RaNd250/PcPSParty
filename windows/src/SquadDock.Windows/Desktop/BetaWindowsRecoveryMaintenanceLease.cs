// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Win32.SafeHandles;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

// Only the two protected concrete machine leases implement this narrow exact
// held health-child observation. No generic caller PID exemption.
internal interface IBetaExactHealthMaintenance
{ bool VerifyForExactHealthProcess(BetaPipeProcessProof.NormalHealthToken owner,SafeProcessHandle child); }

internal sealed class BetaWindowsRecoveryMaintenanceLease : IBetaExecutionMaintenanceLease,IBetaExactHealthMaintenance
{
    private readonly BetaTransactionMaintenance _marker;
    private readonly BetaPipeProcessProof _helper;
    private readonly BetaManualRepairPeer.AcceptedRepairExit _exit;
    private bool _disposed;
    public Guid TransactionId { get; }
    public bool AtomicInstallerHandoffVerified=>false; // actual ordinary UAC/repair and installer qualification remains pending
    private BetaWindowsRecoveryMaintenanceLease(Guid id,BetaTransactionMaintenance marker,BetaPipeProcessProof helper,BetaManualRepairPeer.AcceptedRepairExit exit)
    { TransactionId=id;_marker=marker;_helper=helper;_exit=exit; }
    internal static BetaWindowsRecoveryMaintenanceLease AcquireAfterExplicitRepairExit(Guid id,BetaManualRepairPeer.AcceptedRepairExit exit)
    {
        if(id==Guid.Empty||!exit.Verify())throw new UnauthorizedAccessException("Exact confirmed normal repair exit unavailable.");
        var helper=BetaPipeProcessProof.HoldCurrent(BetaPipePeerRole.ElevatedInteractiveAdministrator);BetaTransactionMaintenance? marker=null;
        try{marker=BetaTransactionMaintenance.Acquire();var lease=new BetaWindowsRecoveryMaintenanceLease(id,marker,helper,exit);if(!lease.VerifyImmediatelyBeforeInstaller())throw new UnauthorizedAccessException("Repair client exclusion unavailable.");return lease;}
        catch{marker?.Dispose();helper.Dispose();throw;}
    }
    internal bool VerifyClientsExcluded()=>!_disposed&&_marker.VerifyOwned()&&_exit.Verify()&&_helper.Verify(()=>checked((uint)Environment.ProcessId))&&
        !BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Running")&&BetaAllSessionClientGuard.IsClear(checked((uint)Environment.ProcessId))&&_marker.VerifyOwned();
    internal bool VerifyImmediatelyBeforeInstaller()=>VerifyClientsExcluded()&&!BetaTransactionMaintenance.Active(BetaTransactionMaintenance.MachineInstallerMarker)&&!BetaTransactionMaintenance.Active(@"Global\SquadDock.Windows.Maintenance")&&!BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Maintenance");
    public bool VerifyForExactHealthProcess(BetaPipeProcessProof.NormalHealthToken owner,SafeProcessHandle child)=>!_disposed&&_marker.VerifyOwned()&&_exit.Verify()&&_exit.MatchesOwner(owner)&&_helper.Verify(()=>checked((uint)Environment.ProcessId))&&
        !BetaTransactionMaintenance.Active(@"Local\SquadDock.Windows.Running")&&BetaAllSessionClientGuard.IsClearWithExactHealth(checked((uint)Environment.ProcessId),owner,child)&&_marker.VerifyOwned();
    public Task<bool> VerifyOwnedAsync(CancellationToken ct){ct.ThrowIfCancellationRequested();return Task.FromResult(VerifyClientsExcluded());}
    public ValueTask DisposeAsync(){if(!_disposed){_disposed=true;_marker.Dispose();_helper.Dispose();_exit.Dispose();}return ValueTask.CompletedTask;}
}
