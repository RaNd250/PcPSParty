// SPDX-License-Identifier: AGPL-3.0-or-later
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>UNWIRED ownership adapter for the normal update path. Only an
/// already authenticated private protected stage can be sealed by this factory.
/// No path, invocation arguments, UAC, execution or recovery authorization come
/// from the caller. The exact durable Installing head is bound for the complete
/// lease lifetime. A stale/failed verification permanently invalidates the lease.</summary>
internal sealed class ProtectedBetaUpdateExecutionLease : IWindowsBetaExecutionFileLease
{
    private readonly ProtectedBetaStage _stage;
    private readonly ProtectedBetaStage.PreparedExecutionLease _prepared;
    private readonly ProtectedBetaJournalStore _journal;
    private readonly BetaJournalReadResult _exactHead;
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1,1);
    private volatile bool _disposed, _invalid;
    public JournalArtifact Artifact { get; }
    public Guid TransactionId { get; }
    public BetaProtectedExecutionPurpose Purpose => BetaProtectedExecutionPurpose.Update;
    public string ProtectedInstallerPath => !_disposed && !_invalid ? _path :
        throw new InvalidOperationException("Protected update package lease is unavailable.");

    private ProtectedBetaUpdateExecutionLease(ProtectedBetaStage stage, ProtectedBetaStage.PreparedExecutionLease prepared,
        ProtectedBetaJournalStore journal, BetaJournalReadResult exactHead, JournalArtifact artifact, Guid transactionId)
    {
        _stage=stage; _prepared=prepared; _journal=journal; _exactHead=exactHead; _path=prepared.InstallerPath;
        Artifact=artifact; TransactionId=transactionId;
    }

    /// <summary>On successful return, ownership of stage transfers to this lease.
    /// A failed seal leaves ownership with the caller; no retry or disposal of
    /// unrelated objects. A future executor must retain the adapter/package and
    /// maintenance lease until the exact process tree has stopped (including
    /// uncertain states). Disposal never confers execution permission.</summary>
    internal static async Task<ProtectedBetaUpdateExecutionLease> SealOwnedAsync(ProtectedBetaStage stage,
        ProtectedBetaJournalStore journal, BetaJournalReadResult exactHead, ReadOnlyMemory<byte> pinnedSpki,
        ReadOnlyMemory<byte> signedBytes, ReadOnlyMemory<byte> signature, BetaReleaseIdentity expected,
        CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var tx=RequirePending(exactHead);
        if(BetaJournalCommit.Read(journal)!=exactHead) throw new InvalidOperationException("Protected update journal changed before seal.");
        var prepared=await stage.SealForFutureExecutionAsync(journal,pinnedSpki,signedBytes,signature,expected,ct).ConfigureAwait(false);
        if(prepared.Artifact!=tx.Target || !string.Equals(prepared.InstallerPath,stage.InstallerPath,StringComparison.Ordinal))
            throw new InvalidOperationException("Sealed stage identity differs from exact pending target.");
        await prepared.VerifyFreshAsync(ct).ConfigureAwait(false);
        if(BetaJournalCommit.Read(journal)!=exactHead) throw new InvalidOperationException("Protected update journal changed during seal.");
        ct.ThrowIfCancellationRequested();
        return new(stage,prepared,journal,exactHead,tx.Target,tx.Id);
    }

    public async Task<bool> VerifyFreshAsync(BetaJournalReadResult exactJournal,CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if(_disposed||_invalid) return false;
            try
            {
                ct.ThrowIfCancellationRequested();
                var tx=RequirePending(exactJournal);
                if(exactJournal!=_exactHead || tx.Id!=TransactionId || tx.Target!=Artifact ||
                    _prepared.Artifact!=Artifact || !string.Equals(_prepared.InstallerPath,_path,StringComparison.Ordinal) ||
                    BetaJournalCommit.Read(_journal)!=_exactHead)
                    throw new InvalidOperationException("Exact protected update lease/journal identity changed.");
                // Prepared lease holds the original protected file/directory handles,
                // verifies exact bytes, pinned key, immutable manifest and journal.
                await _prepared.VerifyFreshAsync(ct).ConfigureAwait(false);
                if(BetaJournalCommit.Read(_journal)!=_exactHead) throw new InvalidOperationException("Protected update journal changed during verification.");
                ct.ThrowIfCancellationRequested(); return true;
            }
            catch(OperationCanceledException) { _invalid=true; throw; }
            catch(Exception) { _invalid=true; return false; }
        }
        finally { _gate.Release(); }
    }

    private static BetaJournalTransaction RequirePending(BetaJournalReadResult head)
    {
        if(!head.State.OptedIn || head.State.Transaction is not {Phase:BetaJournalPhase.Installing} tx || tx.Id==Guid.Empty)
            throw new InvalidOperationException("Exact durably committed Installing phase is required for normal update.");
        return tx;
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if(_disposed) return;
            _disposed=true; _invalid=true;
            // Stage owns the sealed package and pinned ancestors. Its exact
            // identity-safe cleanup retains uncertain/foreign residue. Journal
            // ownership remains with the trusted runtime, not this adapter.
            _stage.Dispose();
        }
        finally { _gate.Release(); }
    }
}
