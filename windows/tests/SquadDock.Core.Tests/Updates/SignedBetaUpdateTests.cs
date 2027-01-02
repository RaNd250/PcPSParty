// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class SignedBetaUpdateTests : IDisposable
{
    private const string Installed = "2027.1.11.0";
    private const string Next = "2027.1.12.0";
    private const string Tag = "v" + Next + "-beta.6";
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string Asset = "Squadock-" + Next + "-Windows-x64-UNSIGNED-BETA-Setup.exe";
    private const string Url = "https://github.com/RaNd250/squadock/releases/download/" + Tag + "/" + Asset;
    private static readonly DateTimeOffset Now = new(2027, 1, 2, 14, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Installer = [1, 2, 3, 4];
    private readonly RSA _key = RSA.Create(3072);
    private static readonly BetaHelperIdentity Helper = new(2, new string('e',64));
    private static readonly BetaReleaseIdentity Expected = new(Tag, 123, Commit, new(Asset, new Uri(Url), Installer.Length));
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = respond(request);
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }
    }
    private static Dictionary<string, object> Fields() => new()
    {
        ["schema"] = 2, ["repository"] = GitHubUpdate.Repository, ["channel"] = "beta", ["platform"] = "windows",
        ["architecture"] = "x64", ["version"] = Next, ["tag"] = Tag, ["release_id"] = 123L, ["serial"] = 24L,
        ["source_commit"] = Commit, ["issued_utc"] = "2027-01-02T13:00:00Z", ["expires_utc"] = "2027-01-03T13:00:00Z",
        ["asset"] = Asset, ["url"] = Url, ["size"] = Installer.Length,
        ["sha256"] = Convert.ToHexString(SHA256.HashData(Installer)).ToLowerInvariant(), ["payload_closure_sha256"] = new string('d', 64), ["helper_protocol"] = 2, ["helper_bundle_sha256"] = Helper.ClosureSha256
    };
    private static byte[] Manifest(string? field = null, object? value = null)
    {
        var fields = Fields();
        if (field is not null) fields[field] = value!;
        return JsonSerializer.SerializeToUtf8Bytes(fields);
    }
    private byte[] Sign(byte[] bytes) => _key.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
    private SignedBetaUpdate Verifier(Func<HttpRequestMessage, HttpResponseMessage>? respond = null) =>
        new(_key.ExportSubjectPublicKeyInfo(), Helper, new Handler(respond ?? (_ => throw new InvalidOperationException("Unexpected network request."))), new Clock());

    [Fact]
    public void AuthenticatesCanonicalPrereleaseWithoutChangingStableGate()
    {
        using var verifier = Verifier();
        var manifest = Manifest();
        var verified = verifier.Verify(manifest, Sign(manifest), Expected, Installed, 23);
        Assert.Equal(Next, verified.Version.ToString());
        Assert.Equal(6, verified.BetaNumber);
        Assert.Equal(123, verified.ReleaseId);
        Assert.Equal(24, verified.Serial);
        Assert.Equal(Commit, verified.SourceCommit);
        Assert.Equal(Expected.Installer, verified.Installer);
        Assert.Equal(new string('d', 64), verified.PayloadClosureSha256);
        Assert.Equal(Helper.Protocol, verified.HelperProtocol); Assert.Equal(Helper.ClosureSha256, verified.HelperClosureSha256);
        using var stable = new GitHubUpdate();
        Assert.False(stable.CanStage);
    }

    [Fact]
    public void AuthenticatingExactBytesRejectsTamperWrongKeyAndWeakKey()
    {
        using var verifier = Verifier();
        var original = Manifest();
        byte[] signature = Sign(original);
        byte[] modified = [..original, (byte)' '];
        Assert.Throws<CryptographicException>(() => verifier.Verify(modified, signature, Expected, Installed, 23));
        using var wrong = RSA.Create(3072);
        var badSig = wrong.SignData(original, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        Assert.Throws<CryptographicException>(() => verifier.Verify(original, badSig, Expected, Installed, 23));
        using var weak = RSA.Create(2048);
        Assert.Throws<CryptographicException>(() => new SignedBetaUpdate(weak.ExportSubjectPublicKeyInfo(), Helper));
        Assert.Throws<CryptographicException>(() => new SignedBetaUpdate(_key.ExportPkcs8PrivateKey(), Helper));
    }

    [Theory]
    [InlineData("schema", 1)]
    [InlineData("repository", "RaNd250/SquadDock")]
    [InlineData("channel", "stable")]
    [InlineData("platform", "macos")]
    [InlineData("architecture", "arm64")]
    [InlineData("version", "2027.01.12.0")]
    [InlineData("version", Installed)]
    [InlineData("tag", "v2027.1.12.0-beta.06")]
    [InlineData("tag", "2027.1.12.0-beta.6")]
    [InlineData("release_id", 122)]
    [InlineData("serial", 23)]
    [InlineData("serial", -1)]
    [InlineData("source_commit", "0000000000000000000000000000000000000000")]
    [InlineData("source_commit", "0123456789ABCDEF0123456789ABCDEF01234567")]
    [InlineData("issued_utc", "2027-01-02T15:00:00Z")]
    [InlineData("expires_utc", "2027-01-02T14:00:00Z")]
    [InlineData("expires_utc", "2027-07-01T13:00:01Z")]
    [InlineData("issued_utc", "2027-01-02T13:00:00+00:00")]
    [InlineData("asset", "unrelated.exe")]
    [InlineData("url", "https://github.com.evil.example/setup.exe")]
    [InlineData("url", Url + "?q=1")]
    [InlineData("size", 0)]
    [InlineData("size", GitHubUpdate.MaxInstallerBytes + 1)]
    [InlineData("sha256", "not-a-hash")]
    [InlineData("payload_closure_sha256", "not-a-hash")]
    [InlineData("payload_closure_sha256", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("extra", "unexpected")]
    public void RejectsEvenCorrectlySignedInvalidManifest(string field, object value)
    {
        using var verifier = Verifier();
        var manifest = Manifest(field, value);
        Assert.Throws<InvalidDataException>(() => verifier.Verify(manifest, Sign(manifest), Expected, Installed, 23));
    }

    [Fact]
    public void AcceptsExact180DayMaximumButRejectsAnythingLonger()
    {
        using var verifier = Verifier();
        var manifest = Manifest("expires_utc", "2027-07-01T13:00:00Z");
        var verified = verifier.Verify(manifest, Sign(manifest), Expected, Installed, 23);
        Assert.Equal(TimeSpan.FromDays(180), verified.ExpiresUtc - verified.IssuedUtc);
        var tooLong = Manifest("expires_utc", "2027-07-01T13:00:01Z");
        Assert.Throws<InvalidDataException>(() => verifier.Verify(tooLong, Sign(tooLong), Expected, Installed, 23));
    }

    [Fact]
    public void RejectsDuplicateMissingWrongTypesMalformedAndRollback()
    {
        using var verifier = Verifier();
        var manifest = Manifest();
        string text = Encoding.UTF8.GetString(manifest);
        byte[] duplicate = Encoding.UTF8.GetBytes(text[..^1] + ",\"schema\":2}");
        var fields = Fields(); fields.Remove("serial");
        byte[][] malformed = [duplicate, JsonSerializer.SerializeToUtf8Bytes(fields), Manifest("size", "4"), "[1]"u8.ToArray(), "{"u8.ToArray()];
        foreach (var bytes in malformed) Assert.Throws<InvalidDataException>(() => verifier.Verify(bytes, Sign(bytes), Expected, Installed, 23));
        Assert.Throws<InvalidDataException>(() => verifier.Verify(manifest, Sign(manifest), Expected, Next, 23));
        Assert.Throws<InvalidDataException>(() => verifier.Verify(manifest, Sign(manifest), Expected, Installed, 24));
        Assert.Throws<InvalidDataException>(() => verifier.Verify(manifest, Sign(manifest), Expected, Installed, -1));
        Assert.Throws<InvalidDataException>(() => verifier.Verify(manifest, Sign(manifest), Expected, Installed, 0));
        Assert.Throws<InvalidDataException>(() => verifier.Verify(manifest, Sign(manifest), Expected with { ReleaseId = 124 }, Installed, 23));
        Assert.Throws<InvalidDataException>(() => verifier.Verify(manifest, Sign(manifest), Expected with { SourceCommit = new string('a', 40) }, Installed, 23));
        Assert.Throws<InvalidDataException>(() => verifier.Verify(manifest, Sign(manifest), Expected with { Installer = Expected.Installer with { Size = 5 } }, Installed, 23));
    }

    [Fact]
    public async Task OptInStagesOnlyExactBytesThroughAllowlistedRedirect()
    {
        int requests = 0;
        using var verifier = Verifier(req =>
        {
            requests++;
            if (req.RequestUri == new Uri(Url))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri("https://release-assets.githubusercontent.com/asset?temporary=1");
                return redirect;
            }
            Assert.Equal("release-assets.githubusercontent.com", req.RequestUri!.Host);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Installer) };
        });
        var bytes = Manifest();
        using var destination = new MemoryStream();
        await Assert.ThrowsAsync<InvalidOperationException>(() => verifier.VerifyAndStageAsync(bytes, Sign(bytes), Expected, Installed, 23, destination, false));
        Assert.Equal(0, requests);
        var staged = await verifier.VerifyAndStageAsync(bytes, Sign(bytes), Expected, Installed, 23, destination, true);
        Assert.Equal(2, requests);
        Assert.Equal(Installer, destination.ToArray());
        Assert.Equal(0, destination.Position);
        Assert.Equal(24, staged.Serial);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task RejectsWrongHashLengthAndOriginAndClearsStage(bool wrongOrigin, bool wrongLength)
    {
        using var verifier = Verifier(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = wrongOrigin ? new HttpRequestMessage(HttpMethod.Get, "https://evil.example/asset") : null,
            Content = new ByteArrayContent(wrongLength ? [1, 2, 3] : [1, 2, 3, 9])
        });
        using var destination = new MemoryStream();
        var bytes = Manifest();
        await Assert.ThrowsAnyAsync<Exception>(() => verifier.VerifyAndStageAsync(bytes, Sign(bytes), Expected, Installed, 23, destination, true));
        Assert.Equal(0, destination.Length);
    }

    [Fact]
    public async Task RejectsUntrustedRedirectCancellationOrOccupiedDestination()
    {
        using var verifier = Verifier(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("https://release-assets.githubusercontent.com.evil.example/setup.exe");
            return response;
        });
        using var destination = new MemoryStream();
        var bytes = Manifest(); var sig = Sign(bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => verifier.VerifyAndStageAsync(bytes, sig, Expected, Installed, 23, destination, true));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => verifier.VerifyAndStageAsync(bytes, sig, Expected, Installed, 23, destination, true, cancellation.Token));
        destination.WriteByte(9);
        await Assert.ThrowsAsync<InvalidOperationException>(() => verifier.VerifyAndStageAsync(bytes, sig, Expected, Installed, 23, destination, true));
        Assert.Equal(new byte[] { 9 }, destination.ToArray());
    }

    private BetaBootstrapEnrollmentAuthorization BootstrapGate() => new(true, true, true, true,
        Convert.ToHexString(SHA256.HashData(_key.ExportSubjectPublicKeyInfo())).ToLowerInvariant(), Helper);

    [Fact]
    public async Task SameVersionBootstrapAcceptedOnlyForExactManualRetainedIdentity()
    {
        using var verifier = Verifier();
        var manifest = Manifest(); var sig = Sign(manifest); var gate = BootstrapGate();
        using var installer = new MemoryStream(Installer);
        var verified = await verifier.VerifyBootstrapAsync(manifest, sig, Expected, Next, Commit, () => gate, installer);
        Assert.Equal(Next, verified.Version.ToString());
        Assert.Equal(24, verified.Serial);
        Assert.Equal(new string('d',64), verified.PayloadClosureSha256);
        Assert.Equal(0, installer.Position);
        // Signed current package is never an ordinary update; burning or lowering a
        // caller-controlled floor cannot turn the normal verifier into bootstrap.
        Assert.Throws<InvalidDataException>(() => verifier.Verify(manifest, sig, Expected, Next, 0));
        Assert.Throws<InvalidDataException>(() => verifier.Verify(manifest, sig, Expected, Installed, 24));
        var current = JournalArtifact.FromVerified(verified, manifest, sig, verified.PayloadClosureSha256);
        var journal = BetaInstallJournal.Initialize(Guid.NewGuid(), "S-1-5-21-1-2-3-1001", gate.IndependentlyVerifiedPinSha256, current);
        Assert.False(journal.OptedIn); Assert.Equal(24, journal.SerialFloor);
    }

    [Fact]
    public async Task BootstrapRejectsAnyMissingAuthorizationOrExistingJournal()
    {
        using var verifier = Verifier();
        byte[] manifest = Manifest(), sig = Sign(manifest);
        var valid = BootstrapGate();
        var gates = new[] { valid with { ExplicitManualEnrollmentApproved = false }, valid with { ProtectedJournalAbsent = false },
            valid with { VerifiedProtectedBootstrapIdentity = false }, valid with { ImmutableGitHubReleaseVerified = false },
            valid with { IndependentlyVerifiedPinSha256 = new string('f',64) },
            valid with { IndependentlyVerifiedHelperIdentity = new(2, new string('f',64)) } };
        foreach (var gate in gates)
        {
            using var installer = new MemoryStream(Installer);
            await Assert.ThrowsAsync<InvalidOperationException>(() => verifier.VerifyBootstrapAsync(manifest, sig, Expected, Next, Commit, () => gate, installer));
            Assert.Equal(0, installer.Position);
        }
        using var retained = new MemoryStream(Installer);
        int reads = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => verifier.VerifyBootstrapAsync(manifest, sig, Expected, Next, Commit,
            () => ++reads == 1 ? valid : valid with { ProtectedJournalAbsent = false }, retained));
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task BootstrapRejectsMismatchedCompiledIdentityExpiredZeroSerialWrongKeyAndInstallerBytes()
    {
        using var verifier = Verifier(); var valid = BootstrapGate();
        byte[] manifest = Manifest(), sig = Sign(manifest);
        using var installer = new MemoryStream(Installer);
        await Assert.ThrowsAsync<InvalidDataException>(() => verifier.VerifyBootstrapAsync(manifest, sig, Expected, Installed, Commit, () => valid, installer));
        await Assert.ThrowsAsync<InvalidDataException>(() => verifier.VerifyBootstrapAsync(manifest, sig, Expected, Next, new string('a',40), () => valid, installer));
        foreach (var invalid in new[] { Manifest("serial", 0), Manifest("expires_utc", "2027-01-02T14:00:00Z"), Manifest("source_commit", new string('a',40)) })
            await Assert.ThrowsAsync<InvalidDataException>(() => verifier.VerifyBootstrapAsync(invalid, Sign(invalid), Expected, Next, Commit, () => valid, installer));
        using var wrong = RSA.Create(3072);
        var badSignature = wrong.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        await Assert.ThrowsAsync<CryptographicException>(() => verifier.VerifyBootstrapAsync(manifest, badSignature, Expected, Next, Commit, () => valid, installer));
        using var wrongBytes = new MemoryStream(new byte[] {1,2,3,9});
        await Assert.ThrowsAsync<CryptographicException>(() => verifier.VerifyBootstrapAsync(manifest, sig, Expected, Next, Commit, () => valid, wrongBytes));
        using var shortBytes = new MemoryStream(new byte[] {1,2,3});
        await Assert.ThrowsAsync<InvalidDataException>(() => verifier.VerifyBootstrapAsync(manifest, sig, Expected, Next, Commit, () => valid, shortBytes));
    }

    [Fact]
    public async Task RequiredHelperIdentityCannotRotateInNormalOrBootstrapManifest()
    {
        using var verifier = Verifier();
        var gate = BootstrapGate();
        foreach (var manifest in new[] { Manifest("helper_protocol", 3), Manifest("helper_bundle_sha256", new string('f',64)),
            Manifest("helper_bundle_sha256", "not-a-hash") })
        {
            var sig = Sign(manifest);
            Assert.Throws<CryptographicException>(() => verifier.Verify(manifest, sig, Expected, Installed, 23));
            using var installer = new MemoryStream(Installer);
            await Assert.ThrowsAsync<CryptographicException>(() => verifier.VerifyBootstrapAsync(manifest, sig, Expected, Next, Commit, () => gate, installer));
        }
        var missing = Fields(); missing.Remove("helper_bundle_sha256");
        byte[] incomplete = JsonSerializer.SerializeToUtf8Bytes(missing);
        Assert.Throws<InvalidDataException>(() => verifier.Verify(incomplete, Sign(incomplete), Expected, Installed, 23));
        Assert.Throws<InvalidDataException>(() => new SignedBetaUpdate(_key.ExportSubjectPublicKeyInfo(), new(3, Helper.ClosureSha256)));
        Assert.Throws<InvalidDataException>(() => new SignedBetaUpdate(_key.ExportSubjectPublicKeyInfo(), new(2, new string('0',64))));
    }

    public void Dispose() => _key.Dispose();
}
