// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Updates;

public sealed record ProtectedJournalSnapshot(IReadOnlyList<ReadOnlyMemory<byte>> Frames, long AnchoredRevision, string AnchoredHeadSha256);

/// <summary>Future machine-protected persistence contract, not implemented in
/// production. Must serialize writers under a machine-wide lock, verify protected
/// ACL/owner/no-reparse handles, compare revision/head and commit the append AND
/// independently protected monotonic anchor durably. False/exception means no
/// side effect is authorized; even a partially written frame must be exposed,
/// never silently omitted to make an older prefix appear current.</summary>
public interface IProtectedBetaJournalStore
{
    ProtectedJournalSnapshot Read();
    bool TryAppendAndAdvanceAnchor(long expectedRevision, string expectedHeadSha256,
        ReadOnlyMemory<byte> exactFrame, long newRevision, string newHeadSha256);
}

/// <summary>Unwired persistence gate. Does not provide a Windows writer and
/// cannot make a disk flush/anchor atomic. A successful verified return means
/// only that the supplied trusted store reported the exact durable journal head.
/// No installer launch, recovery execution or privilege escalation.</summary>
public static class BetaJournalCommit
{
    public static BetaJournalReadResult Read(IProtectedBetaJournalStore store)
    {
        var snapshot = store.Read();
        return BetaJournalCodec.ReadChain(snapshot.Frames, snapshot.AnchoredRevision, snapshot.AnchoredHeadSha256);
    }

    public static BetaJournalReadResult Commit(IProtectedBetaJournalStore store,
        BetaJournalReadResult expectedCurrent, BetaJournalState next)
    {
        var current = Read(store);
        if (current != expectedCurrent) throw new InvalidOperationException("Protected journal changed before transaction append.");
        byte[] frame = BetaJournalCodec.EncodeSuccessor(current, next);
        string nextHash = BetaJournalCodec.ProposedFrameSha256(frame);
        if (!store.TryAppendAndAdvanceAnchor(current.State.Revision, current.HeadSha256, frame, next.Revision, nextHash))
            throw new IOException("Protected journal append/anchor was not durably confirmed.");
        var verified = Read(store);
        if (verified.State != next || verified.HeadSha256 != nextHash)
            throw new InvalidDataException("Protected journal did not return the exact committed successor.");
        return verified;
    }
}
