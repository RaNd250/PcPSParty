// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SquadDock.Core.Updates;

/// <summary>Append-only journal frame. The digest is an integrity/checksum and
/// chain binding, NOT authentication; the store MUST be machine-protected.
/// No live storage writer is provided. A trusted helper must hold a machine-wide
/// lock and confirm durable append before starting the corresponding operation.</summary>
public sealed record BetaJournalFrame(int Schema, string PreviousSha256, BetaJournalState State);
public sealed record BetaJournalReadResult(BetaJournalState State, string HeadSha256);

public static class BetaJournalCodec
{
    public const int MaxFrameBytes = 32 * 1024, MaxFrames = 256;
    private static readonly string Zero = new('0', 64);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 12
    };
    private sealed record Envelope(byte[] Payload, string Sha256);

    public static byte[] EncodeInitial(BetaJournalState initial)
    {
        BetaInstallJournal.Validate(initial);
        if (initial.Revision != 0 || initial.OptedIn || initial.Transaction is not null || initial.HistoricalPrevious is not null ||
            initial.SerialFloor != initial.Current.Serial) throw new InvalidDataException("Invalid initial protected journal enrollment.");
        return Encode(new(1, Zero, initial));
    }

    public static byte[] EncodeSuccessor(BetaJournalReadResult current, BetaJournalState next)
    {
        if (!JournalArtifact.IsDigest(current.HeadSha256)) throw new InvalidDataException("Invalid journal head identity.");
        BetaInstallJournal.ValidateSuccessor(current.State, next);
        return Encode(new(1, current.HeadSha256, next));
    }

    private static byte[] Encode(BetaJournalFrame frame)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(frame, Options);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(payload, JournalArtifact.Digest(payload)), Options);
        if (bytes.Length > MaxFrameBytes) throw new InvalidDataException("Journal frame exceeds bounds.");
        return bytes;
    }

    private static (BetaJournalFrame Frame, string Sha256) Decode(ReadOnlyMemory<byte> record)
    {
        if (record.Length is < 1 or > MaxFrameBytes) throw new InvalidDataException("Invalid journal frame bounds.");
        byte[] snapshot = record.ToArray();
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(snapshot, Options) ?? throw new InvalidDataException("Invalid journal envelope.");
            if (envelope.Payload is null || !JournalArtifact.IsDigest(envelope.Sha256) ||
                !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(envelope.Sha256), SHA256.HashData(envelope.Payload)) ||
                !snapshot.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(envelope, Options)))
                throw new InvalidDataException("Journal envelope is corrupt or noncanonical.");
            var frame = JsonSerializer.Deserialize<BetaJournalFrame>(envelope.Payload, Options) ?? throw new InvalidDataException("Invalid journal frame.");
            if (frame.Schema != 1 || frame.State is null || !JournalArtifact.IsDigest(frame.PreviousSha256) ||
                !envelope.Payload.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(frame, Options)))
                throw new InvalidDataException("Journal payload is corrupt or noncanonical.");
            // Exact canonical roundtrip detects omitted/duplicate fields, alternate
            // casing/order/number forms; future schemas must use explicit migration.
            BetaInstallJournal.Validate(frame.State);
            return (frame, envelope.Sha256);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException or OverflowException or NullReferenceException)
        { throw new InvalidDataException("Invalid protected journal bytes.", ex); }
    }

    /// <summary>Require the current head from an independently protected monotonic
    /// anchor. Missing/torn/latest-corrupt records, removed tail or replayed prefix
    /// fail closed; NEVER scan backwards for an older valid record. Compaction is
    /// intentionally unsupported until its crash/replay semantics are tested.</summary>
    public static BetaJournalReadResult ReadChain(IReadOnlyList<ReadOnlyMemory<byte>> records, long anchoredRevision, string anchoredHeadSha256)
    {
        if (records.Count is < 1 or > MaxFrames || anchoredRevision < 0 || !JournalArtifact.IsDigest(anchoredHeadSha256) ||
            anchoredRevision != records.Count - 1) throw new InvalidDataException("Protected journal and anchor do not match.");
        BetaJournalState? prior = null; string priorHash = Zero;
        foreach (var record in records)
        {
            var (frame, hash) = Decode(record);
            if (frame.PreviousSha256 != priorHash) throw new InvalidDataException("Protected journal chain is incomplete or replayed.");
            if (prior is null)
            {
                // Recheck the initial record constraints without mutating state.
                _ = EncodeInitial(frame.State);
            }
            else BetaInstallJournal.ValidateSuccessor(prior, frame.State);
            prior = frame.State; priorHash = hash;
        }
        if (prior is null || prior.Revision != anchoredRevision || priorHash != anchoredHeadSha256)
            throw new InvalidDataException("Protected journal high-water anchor mismatch.");
        return new(prior, priorHash);
    }

    /// <summary>Compute digest for a proposed frame before protected persistence.
    /// A trusted writer must commit the append AND matching protected anchor before
    /// a transition can authorize any side effect. A mismatch blocks all use.
    /// This method only validates bytes; it does not persist or authorize anything.</summary>
    public static string ProposedFrameSha256(ReadOnlyMemory<byte> record) => Decode(record).Sha256;
}
