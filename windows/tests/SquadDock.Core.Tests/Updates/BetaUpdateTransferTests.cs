// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class BetaUpdateTransferTests : IDisposable
{
    private const string Installed = "2027.1.11.0", Target = "2027.1.12.0", Tag = "v2027.1.12.0-beta.6";
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string Asset = "Squadock-2027.1.12.0-Windows-x64-UNSIGNED-BETA-Setup.exe";
    private const string Url = "https://github.com/RaNd250/squadock/releases/download/" + Tag + "/" + Asset;
    private static readonly byte[] Installer = [10, 20, 30, 40];
    private static readonly BetaReleaseIdentity Expected = new(Tag, 123, Commit, new(Asset, new Uri(Url), Installer.Length));
    private static readonly BetaHelperIdentity Helper = new(2, new string('e',64));
    private static readonly ProtectedBetaInstallState State = new(Installed, 23, true, Helper);
    private static readonly byte[] Challenge = Enumerable.Range(1, 32).Select(x => (byte)x).ToArray();
    private readonly RSA _key = RSA.Create(3072);
    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2027, 1, 2, 14, 0, 0, TimeSpan.Zero);
    }
    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Transfer and protected staging must not use the network.");
    }
    private static byte[] Manifest() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        schema = 2, repository = GitHubUpdate.Repository, channel = "beta", platform = "windows", architecture = "x64",
        version = Target, tag = Tag, release_id = 123L, serial = 24L, source_commit = Commit,
        issued_utc = "2027-01-02T13:00:00Z", expires_utc = "2027-01-03T13:00:00Z", asset = Asset, url = Url,
        size = Installer.Length, sha256 = Convert.ToHexString(SHA256.HashData(Installer)).ToLowerInvariant(), payload_closure_sha256 = new string('d', 64), helper_protocol = 2, helper_bundle_sha256 = Helper.ClosureSha256
    });
    private byte[] Sign(byte[] bytes) => _key.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
    private SignedBetaUpdate Verifier() => new(_key.ExportSubjectPublicKeyInfo(), Helper, new NoNetwork(), new Clock());
    private async Task<byte[]> Frame(bool badSignature = false)
    {
        byte[] manifest = Manifest(), signature = Sign(manifest);
        if (badSignature) signature[0] ^= 0x80;
        using var wire = new MemoryStream(); using var installer = new MemoryStream(Installer);
        await BetaUpdateTransfer.WriteAsync(wire, Challenge, Expected, manifest, signature, installer);
        return wire.ToArray();
    }
    [Fact]
    public async Task TransfersExactSignedBytesThenIndependentProtectedStageReverifiesWithoutNetwork()
    {
        using var wire = new MemoryStream(await Frame());
        var input = await BetaUpdateTransfer.ReadHeaderAsync(wire, Challenge);
        using var payload = input.Payload; using var verifier = Verifier(); using var output = new MemoryStream();
        Assert.Equal(Expected, input.Expected); Assert.Equal(Manifest(), input.Manifest.ToArray());
        int reads = 0;
        var result = await ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, input.Manifest, input.Signature, input.Expected,
            () => { reads++; return State; }, payload, output);
        Assert.Equal(24L, result.Serial); Assert.Equal(2, reads); Assert.Equal(Installer, output.ToArray()); Assert.Equal(wire.Length, wire.Position);
    }
    [Fact]
    public async Task RejectsWrongChallengeAndUncorrelatedFrameBeforePayload()
    {
        using var wire = new MemoryStream(await Frame()); byte[] wrong = Challenge.ToArray(); wrong[0] ^= 1;
        await Assert.ThrowsAsync<InvalidDataException>(() => BetaUpdateTransfer.ReadHeaderAsync(wire, wrong));
        Assert.True(wire.Position < wire.Length - Installer.Length);
    }
    [Theory]
    [InlineData("magic")]
    [InlineData("tag-size")]
    [InlineData("manifest-size")]
    [InlineData("signature-size")]
    [InlineData("installer-size")]
    [InlineData("commit")]
    public async Task RejectsInvalidBoundsOrMetadataBeforeAllocatingPayload(string field)
    {
        byte[] frame = await Frame();
        switch (field)
        {
            case "magic": frame[0] ^= 1; break;
            case "tag-size": BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(36), ushort.MaxValue); break;
            case "manifest-size": BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(38), ushort.MaxValue); break;
            case "signature-size": BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(40), 1); break;
            case "installer-size": BinaryPrimitives.WriteInt64LittleEndian(frame.AsSpan(50), GitHubUpdate.MaxInstallerBytes + 1); break;
            case "commit": frame[58] = 0xff; break;
        }
        using var wire = new MemoryStream(frame);
        await Assert.ThrowsAsync<InvalidDataException>(() => BetaUpdateTransfer.ReadHeaderAsync(wire, Challenge));
    }
    [Theory]
    [InlineData("truncated")]
    [InlineData("trailer")]
    [InlineData("payload")]
    [InlineData("extra")]
    public async Task ProtectedStageDiscardsTruncatedTamperedOrExtraFramedBytes(string change)
    {
        byte[] frame = await Frame();
        switch(change)
        {
            case "truncated": frame = frame[..^1]; break;
            case "trailer": frame[^1] ^= 1; break;
            case "payload": frame[frame.Length - 36 - Installer.Length] ^= 1; break;
            case "extra": frame = [..frame, 99]; break;
        }
        using var wire = new MemoryStream(frame); var input = await BetaUpdateTransfer.ReadHeaderAsync(wire, Challenge);
        using var payload = input.Payload; using var verifier = Verifier(); using var output = new MemoryStream();
        await Assert.ThrowsAnyAsync<Exception>(() => ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, input.Manifest,
            input.Signature, input.Expected, () => State, payload, output));
        Assert.Equal(0, output.Length);
    }
    [Fact]
    public async Task SignatureRejectedBeforeReadingAnyFramedInstallerByte()
    {
        using var wire = new MemoryStream(await Frame(badSignature: true)); var input = await BetaUpdateTransfer.ReadHeaderAsync(wire, Challenge);
        long position = wire.Position; using var payload = input.Payload; using var verifier = Verifier(); using var output = new MemoryStream();
        await Assert.ThrowsAsync<CryptographicException>(() => ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier,
            input.Manifest, input.Signature, input.Expected, () => State, payload, output));
        Assert.Equal(position, wire.Position); Assert.Equal(0, output.Length);
    }
    [Theory]
    [InlineData(new byte[] { 10, 20 })]
    [InlineData(new byte[] { 10, 20, 30, 40, 50 })]
    public async Task SenderRefusesTruncatedOrExtraSource(byte[] bytes)
    {
        using var wire = new MemoryStream(); using var installer = new MemoryStream(bytes); byte[] manifest = Manifest();
        await Assert.ThrowsAsync<InvalidDataException>(() => BetaUpdateTransfer.WriteAsync(wire, Challenge, Expected, manifest, Sign(manifest), installer));
        // Transfer failed before a valid trailer; a receiver cannot accept it.
        using var read = new MemoryStream(wire.ToArray()); var input = await BetaUpdateTransfer.ReadHeaderAsync(read, Challenge);
        using var payload = input.Payload; using var verifier = Verifier(); using var output = new MemoryStream();
        await Assert.ThrowsAnyAsync<Exception>(() => ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, input.Manifest,
            input.Signature, input.Expected, () => State, payload, output)); Assert.Equal(0, output.Length);
    }
    public void Dispose() => _key.Dispose();
}
