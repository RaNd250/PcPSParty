// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>Fixed, bounded single-value HKLM anchor format. Integrity depends
/// on the independently verified protected key ACL, not a local checksum.</summary>
internal sealed record ProtectedBetaJournalAnchor(int Schema, long Revision, string HeadSha256, long SerialFloor,
    Guid InstallId, string PinnedKeySha256)
{
    private const int MaxBytes = 2048;
    private static readonly JsonSerializerOptions Options = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 2 };
    private static bool Hex(string? value) => value is not null && Regex.IsMatch(value, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
    internal void Validate()
    {
        if (Schema != 1 || Revision is < 0 or >= BetaJournalCodec.MaxFrames || SerialFloor <= 0 || InstallId == Guid.Empty || !Hex(HeadSha256) || !Hex(PinnedKeySha256))
            throw new InvalidDataException("Invalid protected HKLM anchor.");
    }
    internal static ProtectedBetaJournalAnchor From(BetaJournalReadResult head) => new(1, head.State.Revision, head.HeadSha256,
        head.State.SerialFloor, head.State.InstallId, head.State.PinnedKeySha256);
    internal void Match(BetaJournalReadResult head)
    {
        Validate(); if (this != From(head)) throw new InvalidDataException("Protected journal and independent anchor do not match.");
    }
    internal byte[] Encode()
    {
        Validate(); byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(this, Options);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Protected anchor exceeds bounds."); return bytes;
    }
    internal static ProtectedBetaJournalAnchor Decode(byte[] bytes)
    {
        if (bytes.Length is < 1 or > MaxBytes) throw new InvalidDataException("Invalid protected anchor bounds.");
        try
        {
            var anchor = JsonSerializer.Deserialize<ProtectedBetaJournalAnchor>(bytes, Options) ?? throw new InvalidDataException("Invalid protected anchor.");
            if (!bytes.AsSpan().SequenceEqual(anchor.Encode())) throw new InvalidDataException("Noncanonical protected anchor.");
            return anchor;
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid protected anchor bytes.", ex); }
    }
    internal static bool SelfTest()
    {
        var anchor = new ProtectedBetaJournalAnchor(1, 3, new('a',64), 24, Guid.NewGuid(), new('b',64));
        if (Decode(anchor.Encode()) != anchor) return false;
        try { _ = Decode(anchor.Encode().Append((byte)' ').ToArray()); return false; } catch (InvalidDataException) { }
        try { _ = (anchor with { SerialFloor = 0 }).Encode(); return false; } catch (InvalidDataException) { }
        return true;
    }
}
