// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SquadDock.Core.Updates;

/// <summary>Untrusted framed update input. The recipient MUST independently
/// authenticate the original bytes with its enrolled key and protected state
/// before passing Payload to its protected staging implementation.</summary>
public sealed record BetaTransferInput(BetaReleaseIdentity Expected, ReadOnlyMemory<byte> Manifest,
    ReadOnlyMemory<byte> Signature, Stream Payload);

/// <summary>Single bounded transfer over an already authenticated connection.
/// No path, command, credential, account data, key, process launch or elevation
/// crosses this interface. The challenge correlates an authorized request; it
/// is not a substitute for OS peer authentication or manifest verification.</summary>
public static class BetaUpdateTransfer
{
    public const int ChallengeBytes = 32;
    private const int HeaderBytes = 98, MaxTagBytes = 64;
    private static readonly byte[] Magic = "SDB2"u8.ToArray();
    private static readonly byte[] Trailer = "SDE2"u8.ToArray();

    public static async Task WriteAsync(Stream destination, ReadOnlyMemory<byte> challenge,
        BetaReleaseIdentity expected, ReadOnlyMemory<byte> manifest, ReadOnlyMemory<byte> signature,
        Stream installer, CancellationToken ct = default)
    {
        if (!destination.CanWrite || !installer.CanRead || ReferenceEquals(destination, installer))
            throw new InvalidOperationException("Separate input and output streams are required.");
        var canonical = ValidateIdentity(expected.Tag, expected.ReleaseId, expected.SourceCommit, expected.Installer.Size);
        if (canonical != expected) throw new InvalidDataException("Invalid transfer installer identity.");
        byte[] nonce = ValidateChallenge(challenge), signed = manifest.ToArray(), sig = signature.ToArray();
        ValidateLengths(signed.Length, sig.Length);
        byte[] tag = Encoding.ASCII.GetBytes(expected.Tag);
        var head = new byte[HeaderBytes];
        Magic.CopyTo(head, 0); nonce.CopyTo(head, 4);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(36), checked((ushort)tag.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(38), checked((ushort)signed.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(40), checked((ushort)sig.Length));
        BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(42), expected.ReleaseId);
        BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(50), expected.Installer.Size);
        Encoding.ASCII.GetBytes(expected.SourceCommit).CopyTo(head, 58);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromMinutes(10)); var token = lifetime.Token;
        await destination.WriteAsync(head, token).ConfigureAwait(false);
        await destination.WriteAsync(tag, token).ConfigureAwait(false);
        await destination.WriteAsync(signed, token).ConfigureAwait(false);
        await destination.WriteAsync(sig, token).ConfigureAwait(false);
        byte[] buffer = new byte[65536]; long remaining = expected.Installer.Size;
        while (remaining > 0)
        {
            int read = await installer.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), token).ConfigureAwait(false);
            if (read <= 0) throw new InvalidDataException("Truncated beta transfer payload.");
            await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false); remaining -= read;
        }
        if (await installer.ReadAsync(buffer.AsMemory(0, 1), token).ConfigureAwait(false) != 0)
            throw new InvalidDataException("Beta transfer payload exceeds signed length.");
        await destination.WriteAsync(Trailer, token).ConfigureAwait(false);
        await destination.WriteAsync(nonce, token).ConfigureAwait(false);
        await destination.FlushAsync(token).ConfigureAwait(false);
    }

    public static async Task<BetaTransferInput> ReadHeaderAsync(Stream source,
        ReadOnlyMemory<byte> expectedChallenge, CancellationToken ct = default)
    {
        if (!source.CanRead) throw new InvalidOperationException("Readable transfer stream required.");
        byte[] nonce = ValidateChallenge(expectedChallenge), head = new byte[HeaderBytes];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await source.ReadExactlyAsync(head, token).ConfigureAwait(false);
        if (!head.AsSpan(0, 4).SequenceEqual(Magic) || !CryptographicOperations.FixedTimeEquals(head.AsSpan(4, ChallengeBytes), nonce))
            throw new InvalidDataException("Invalid beta transfer request.");
        int tagBytes = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(36));
        int manifestBytes = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(38));
        int signatureBytes = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(40));
        ValidateLengths(manifestBytes, signatureBytes);
        if (tagBytes is < 1 or > MaxTagBytes) throw new InvalidDataException("Invalid beta transfer tag length.");
        long releaseId = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(42));
        long size = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(50));
        byte[] tag = new byte[tagBytes]; await source.ReadExactlyAsync(tag, token).ConfigureAwait(false);
        var expected = ValidateIdentity(Encoding.ASCII.GetString(tag), releaseId,
            Encoding.ASCII.GetString(head.AsSpan(58, 40)), size);
        byte[] manifest = new byte[manifestBytes], signature = new byte[signatureBytes];
        await source.ReadExactlyAsync(manifest, token).ConfigureAwait(false);
        await source.ReadExactlyAsync(signature, token).ConfigureAwait(false);
        return new(expected, manifest, signature, new PayloadStream(source, size, nonce));
    }

    private static byte[] ValidateChallenge(ReadOnlyMemory<byte> challenge)
    {
        if (challenge.Length != ChallengeBytes || challenge.Span.IndexOfAnyExcept((byte)0) < 0)
            throw new InvalidDataException("Invalid beta transfer challenge.");
        return challenge.ToArray();
    }
    private static void ValidateLengths(int manifest, int signature)
    {
        if (manifest is < 1 or > SignedBetaUpdate.MaxManifestBytes || signature is < 384 or > SignedBetaUpdate.MaxSignatureBytes)
            throw new InvalidDataException("Invalid beta transfer signature or manifest length.");
    }
    private static BetaReleaseIdentity ValidateIdentity(string tag, long releaseId, string commit, long size)
    {
        if (tag.Length > MaxTagBytes || releaseId <= 0 || size <= 0 || size > GitHubUpdate.MaxInstallerBytes ||
            !Regex.IsMatch(commit, @"\A[0-9a-f]{40}\z", RegexOptions.CultureInvariant) || commit.All(c => c == '0'))
            throw new InvalidDataException("Invalid beta transfer identity.");
        var match = Regex.Match(tag, @"\Av([0-9]{4}\.[0-9]{1,2}\.[0-9]+\.0)-beta\.[1-9][0-9]{0,5}\z", RegexOptions.CultureInvariant);
        if (!match.Success) throw new InvalidDataException("Invalid beta transfer tag.");
        Version version = GitHubUpdate.ParseVersion(match.Groups[1].Value);
        string name = $"Squadock-{version}-Windows-x64-UNSIGNED-BETA-Setup.exe";
        return new(tag, releaseId, commit, new(name, new Uri($"https://github.com/{GitHubUpdate.Repository}/releases/download/{tag}/{name}"), size));
    }

    /// <summary>Single payload frame, not the underlying IPC stream. At the
    /// signed-length boundary, require the exact correlated trailer before EOF.
    /// A recipient closes the authenticated connection after one request, never
    /// interprets bytes after the trailer as another command. Seekable fixture
    /// streams additionally reject any trailing bytes outside the frame.</summary>
    private sealed class PayloadStream(Stream source, long length, byte[] challenge) : Stream
    {
        private long remaining = length;
        private bool trailerChecked;
        private bool disposed;
        public override bool CanRead => !disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Asynchronous transfer only.");
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (buffer.Length == 0) return 0;
            if (remaining > 0)
            {
                int read = await source.ReadAsync(buffer[..(int)Math.Min(remaining, buffer.Length)], ct).ConfigureAwait(false);
                if (read <= 0) throw new InvalidDataException("Truncated beta transfer payload.");
                remaining -= read; return read;
            }
            if (!trailerChecked)
            {
                byte[] end = new byte[4 + ChallengeBytes]; await source.ReadExactlyAsync(end, ct).ConfigureAwait(false);
                if (!end.AsSpan(0, 4).SequenceEqual(Trailer) || !CryptographicOperations.FixedTimeEquals(end.AsSpan(4), challenge) ||
                    (source.CanSeek && source.Position != source.Length)) throw new InvalidDataException("Invalid beta transfer trailer.");
                trailerChecked = true;
            }
            return 0;
        }
        protected override void Dispose(bool disposing) { disposed = true; base.Dispose(disposing); } // caller owns IPC connection
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
