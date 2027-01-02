// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class ProtectedBetaStagingTests : IDisposable
{
    private const string Installed = "2027.1.11.0", Target = "2027.1.12.0", Tag = "v2027.1.12.0-beta.6";
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string Asset = "Squadock-2027.1.12.0-Windows-x64-UNSIGNED-BETA-Setup.exe";
    private const string Url = "https://github.com/RaNd250/squadock/releases/download/" + Tag + "/" + Asset;
    private static readonly byte[] Installer = [10, 20, 30, 40];
    private static readonly BetaReleaseIdentity Expected = new(Tag, 123, Commit, new(Asset, new Uri(Url), Installer.Length));
    private static readonly BetaHelperIdentity Helper = new(2, new string('e',64));
    private static readonly ProtectedBetaInstallState State = new(Installed, 23, true, Helper);
    private readonly RSA _key = RSA.Create(3072);
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 2, 14, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Protected staging must not use the network.");
    }
    private static byte[] Manifest() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        schema = 2, repository = GitHubUpdate.Repository, channel = "beta", platform = "windows", architecture = "x64",
        version = Target, tag = Tag, release_id = 123L, serial = 24L, source_commit = Commit,
        issued_utc = "2027-01-02T13:00:00Z", expires_utc = "2027-01-03T13:00:00Z", asset = Asset, url = Url,
        size = Installer.Length, sha256 = Convert.ToHexString(SHA256.HashData(Installer)).ToLowerInvariant(), payload_closure_sha256 = new string('d', 64), helper_protocol = 2, helper_bundle_sha256 = Helper.ClosureSha256
    });
    private byte[] Sign(byte[] bytes) => _key.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
    private SignedBetaUpdate Verifier(Clock? clock = null) => new(_key.ExportSubjectPublicKeyInfo(), Helper, new NoNetwork(), clock ?? new Clock());

    [Fact]
    public async Task CopiesExactAuthenticatedBytesAndReadsProtectedStateTwiceWithoutNetwork()
    {
        using var verifier = Verifier(); using var input = new MemoryStream(Installer); using var output = new MemoryStream();
        byte[] manifest = Manifest(); int reads = 0;
        var result = await ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, manifest, Sign(manifest), Expected,
            () => { reads++; return State; }, input, output);
        Assert.Equal(24, result.Serial); Assert.Equal(Commit, result.SourceCommit); Assert.Equal(2, reads);
        Assert.Equal(Installer, output.ToArray()); Assert.Equal(0, output.Position);
    }

    [Theory]
    [InlineData(new byte[] { 10, 20 })]
    [InlineData(new byte[] { 10, 20, 30, 40, 50 })]
    [InlineData(new byte[] { 10, 20, 30, 99 })]
    public async Task DiscardsTruncatedExtraOrTamperedInput(byte[] bytes)
    {
        using var verifier = Verifier(); using var input = new MemoryStream(bytes); using var output = new MemoryStream();
        byte[] manifest = Manifest();
        await Assert.ThrowsAnyAsync<Exception>(() => ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, manifest, Sign(manifest), Expected, () => State, input, output));
        Assert.Equal(0, output.Length);
    }

    [Theory]
    [InlineData(false, 23L, Installed)]
    [InlineData(true, 24L, Installed)]
    [InlineData(true, 23L, Target)]
    public async Task RechecksOptInVersionAndSerialAfterCopy(bool optedIn, long serial, string version)
    {
        using var verifier = Verifier(); using var input = new MemoryStream(Installer); using var output = new MemoryStream();
        byte[] manifest = Manifest(); int reads = 0;
        await Assert.ThrowsAnyAsync<Exception>(() => ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, manifest, Sign(manifest), Expected,
            () => ++reads == 1 ? State : new(version, serial, optedIn, Helper), input, output));
        Assert.Equal(2, reads); Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task RejectsChangedProtectedHelperBeforeCopyAndAfterCopy()
    {
        using var verifier = Verifier(); using var input = new MemoryStream(Installer); using var output = new MemoryStream();
        byte[] manifest = Manifest(); var sig = Sign(manifest);
        var changed = State with { HelperIdentity = new(2, new string('f',64)) };
        await Assert.ThrowsAsync<CryptographicException>(() => ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, manifest, sig, Expected,
            () => changed, input, output));
        Assert.Equal(0, input.Position); Assert.Equal(0, output.Length);
        int reads = 0;
        await Assert.ThrowsAsync<CryptographicException>(() => ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, manifest, sig, Expected,
            () => ++reads == 1 ? State : changed, input, output));
        Assert.Equal(2, reads); Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task RechecksExpiryAfterCopy()
    {
        var clock = new Clock(); using var verifier = Verifier(clock); using var input = new MemoryStream(Installer); using var output = new MemoryStream();
        byte[] manifest = Manifest(); int reads = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, manifest, Sign(manifest), Expected,
            () => { if (++reads == 2) clock.Now = clock.Now.AddDays(2); return State; }, input, output));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task RejectsWrongSignatureOrSourceBeforeReadingCallerBytes()
    {
        using var verifier = Verifier(); using var input = new MemoryStream(Installer); using var output = new MemoryStream();
        byte[] manifest = Manifest(); byte[] bad = Sign(manifest); bad[0] ^= 0x80;
        await Assert.ThrowsAsync<CryptographicException>(() => ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, manifest, bad, Expected, () => State, input, output));
        await Assert.ThrowsAsync<InvalidDataException>(() => ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, manifest, Sign(manifest),
            Expected with { SourceCommit = new string('a', 40) }, () => State, input, output));
        Assert.Equal(0, input.Position); Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task CancellationDiscardsDestinationAndNeverChangesProtectedState()
    {
        using var verifier = Verifier(); using var input = new MemoryStream(Installer); using var output = new MemoryStream();
        byte[] manifest = Manifest(); using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, manifest, Sign(manifest), Expected,
            () => State, input, output, cancelled.Token));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task RefusesNonemptyOrSharedSourceDestination()
    {
        using var verifier = Verifier(); using var input = new MemoryStream(Installer); using var output = new MemoryStream([1]);
        byte[] manifest = Manifest();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, manifest, Sign(manifest), Expected, () => State, input, output));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ProtectedBetaStaging.VerifyCopyAndReverifyAsync(verifier, manifest, Sign(manifest), Expected, () => State, input, input));
        Assert.Equal(1, output.Length); Assert.Equal(0, input.Position);
    }

    public void Dispose() => _key.Dispose();
}
