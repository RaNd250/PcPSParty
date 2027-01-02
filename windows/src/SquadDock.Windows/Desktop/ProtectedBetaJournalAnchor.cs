// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SquadDock.Core.Updates;

namespace SquadDock.Windows.Desktop;

/// <summary>Fixed, bounded single-value HKLM anchor format. Integrity depends
/// on the independently verified protected key ACL, not a local checksum.</summary>
internal sealed record ProtectedBetaJournalAnchor(int Schema, long Revision, string HeadSha256, long SerialFloor,
    Guid InstallId, string PinnedKeySha256, string Version, string AuthorizedUserSid, bool OptedIn, bool HasPendingTransaction, int HelperProtocol, string HelperClosureSha256)
{
    private const int MaxBytes = 2048;
    private static readonly JsonSerializerOptions Options = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 2 };
    private static bool Hex(string? value) => value is not null && Regex.IsMatch(value, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
    // Conservative account SID shape; reject well-known groups such as Users,
    // Everyone and Authenticated Users even if their textual SID is canonical.
    // Actual WindowsIdentity.User must still match during discovery/enrollment.
    internal static bool EligibleReaderSid(string? value) => BetaInstallJournal.IsCanonicalNormalUserSid(value) &&
        Regex.IsMatch(value!, @"\AS-1-(?:5-21-[0-9]+-[0-9]+-[0-9]+-[0-9]+|12-1-[0-9]+-[0-9]+-[0-9]+-[0-9]+)\z", RegexOptions.CultureInvariant);

    internal void Validate()
    {
        if (Schema != 2 || Revision is < 0 or >= BetaJournalCodec.MaxFrames || SerialFloor <= 0 || InstallId == Guid.Empty || !Hex(HeadSha256) || !Hex(PinnedKeySha256) || !EligibleReaderSid(AuthorizedUserSid) || !new BetaHelperIdentity(HelperProtocol,HelperClosureSha256).IsValid)
            throw new InvalidDataException("Invalid protected HKLM anchor.");
        _ = GitHubUpdate.ParseVersion(Version);
    }
    internal static ProtectedBetaJournalAnchor From(BetaJournalReadResult head) => new(2, head.State.Revision, head.HeadSha256,
        head.State.SerialFloor, head.State.InstallId, head.State.PinnedKeySha256, head.State.Current.Version, head.State.AuthorizedUserSid, head.State.OptedIn, head.State.Transaction is not null, head.State.HelperProtocol, head.State.HelperClosureSha256);
    internal void Match(BetaJournalReadResult head)
    {
        Validate(); if (this != From(head)) throw new InvalidDataException("Protected journal and independent anchor do not match.");
    }
    internal void MatchReader(string enrolledReaderSid)
    {
        Validate(); if (AuthorizedUserSid != enrolledReaderSid) throw new UnauthorizedAccessException("Protected anchor reader ACL does not match enrolled owner.");
    }
    internal ProtectedBetaInstallState? DiscoveryState(string currentUserSid, string compiledVersion, ReadOnlySpan<byte> compiledSpki, int compiledProtocol, bool requireOptIn=true)
    {
        Validate();
        // Validate the compiled pin without asserting helper readiness. This is
        // only a protected metadata snapshot, never proof of a launch permit.
        if ((requireOptIn && !OptedIn) || HasPendingTransaction || currentUserSid != AuthorizedUserSid || compiledVersion != Version || compiledProtocol != HelperProtocol ||
            BetaUpdateBootstrapPolicy.Evaluate(compiledSpki, false, false) != BetaUpdateBootstrapState.ProtectedHelperUnavailable ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(compiledSpki), Convert.FromHexString(PinnedKeySha256))) return null;
        return new(Version, SerialFloor, OptedIn,new BetaHelperIdentity(HelperProtocol,HelperClosureSha256));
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
        const string sid = "S-1-5-21-1-2-3-1001", version = "2027.1.12.0";
        // Fixture key is ephemeral, never enrolled or persisted.
        using var key = RSA.Create(3072); byte[] spki = key.ExportSubjectPublicKeyInfo();
        string pin = Convert.ToHexString(SHA256.HashData(spki)).ToLowerInvariant();
        var anchor = new ProtectedBetaJournalAnchor(2, 3, new('a',64), 24, Guid.NewGuid(), pin, version, sid, true, false,2,new string('e',64));
        if (Decode(anchor.Encode()) != anchor || anchor.DiscoveryState(sid, version, spki,2) is not { SerialFloor: 24, BetaUpdatesOptedIn: true, HelperIdentity.Protocol: 2 } ||
            anchor.DiscoveryState(sid + "1", version, spki,2) is not null || anchor.DiscoveryState(sid, "2027.1.11.0", spki,2) is not null ||
            anchor.DiscoveryState(sid, version, [],2) is not null || anchor.DiscoveryState(sid,version,spki,3) is not null || (anchor with { OptedIn = false }).DiscoveryState(sid, version, spki,2) is not null ||
            (anchor with { HasPendingTransaction = true }).DiscoveryState(sid, version, spki,2) is not null) return false;
        using var wrong = RSA.Create(3072);
        if (anchor.DiscoveryState(sid, version, wrong.ExportSubjectPublicKeyInfo(),2) is not null ||
            EligibleReaderSid("S-1-5-32-545") || EligibleReaderSid("S-1-1-0") || EligibleReaderSid("S-1-5-11")) return false;
        try { anchor.MatchReader(sid + "1"); return false; } catch (UnauthorizedAccessException) { }
        try { _ = Decode(anchor.Encode().Append((byte)' ').ToArray()); return false; } catch (InvalidDataException) { }
        try { _ = (anchor with { SerialFloor = 0 }).Encode(); return false; } catch (InvalidDataException) { }
        return true;
    }
}
