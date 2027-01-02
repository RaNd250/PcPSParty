// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;

namespace SquadDock.Core.Updates;

/// <summary>Bounded acknowledgement only. No path, command, credential or
/// installation result. VerifiedStaging acknowledges independent staged-byte
/// verification; it is not permission or evidence of an installation.</summary>
public enum BetaPipeAcknowledgement : byte { Rejected = 1, VerifiedStaging = 2 }

public static class BetaPipeResponse
{
    private const int Size = 4 + BetaUpdateTransfer.ChallengeBytes + 1;
    private static readonly byte[] Magic = "SBR2"u8.ToArray();

    public static async Task WriteAsync(Stream destination, ReadOnlyMemory<byte> challenge,
        BetaPipeAcknowledgement result, CancellationToken ct = default)
    {
        if (!destination.CanWrite || !ValidChallenge(challenge.Span) || !ValidResult(result))
            throw new InvalidDataException("Invalid beta pipe response.");
        byte[] frame = new byte[Size]; Magic.CopyTo(frame, 0); challenge.Span.CopyTo(frame.AsSpan(4));
        frame[^1] = (byte)result;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct); lifetime.CancelAfter(TimeSpan.FromSeconds(15));
        await destination.WriteAsync(frame, lifetime.Token).ConfigureAwait(false);
        await destination.FlushAsync(lifetime.Token).ConfigureAwait(false);
    }
    public static async Task<BetaPipeAcknowledgement> ReadAsync(Stream source, ReadOnlyMemory<byte> challenge, CancellationToken ct = default)
    {
        if (!source.CanRead || !ValidChallenge(challenge.Span)) throw new InvalidDataException("Invalid beta pipe response.");
        byte[] expected = challenge.ToArray(), frame = new byte[Size];
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct); lifetime.CancelAfter(TimeSpan.FromSeconds(15));
        await source.ReadExactlyAsync(frame, lifetime.Token).ConfigureAwait(false);
        var result = (BetaPipeAcknowledgement)frame[^1];
        if (!frame.AsSpan(0,4).SequenceEqual(Magic) || !CryptographicOperations.FixedTimeEquals(frame.AsSpan(4,BetaUpdateTransfer.ChallengeBytes),expected) ||
            !ValidResult(result) || (source.CanSeek && source.Position != source.Length)) throw new InvalidDataException("Invalid beta pipe response.");
        return result;
    }
    private static bool ValidChallenge(ReadOnlySpan<byte> value) => value.Length == BetaUpdateTransfer.ChallengeBytes && value.IndexOfAnyExcept((byte)0) >= 0;
    private static bool ValidResult(BetaPipeAcknowledgement result) => result is BetaPipeAcknowledgement.Rejected or BetaPipeAcknowledgement.VerifiedStaging;
}
