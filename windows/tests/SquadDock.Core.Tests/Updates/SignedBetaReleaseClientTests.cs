// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public sealed class SignedBetaReleaseClientTests : IDisposable
{
    private const string Api = "https://api.github.com/repos/RaNd250/squadock";
    private const string Repo = "https://github.com/RaNd250/squadock";
    private const string Installed = "2027.1.11.0";
    private const string Next = "2027.1.12.0";
    private const string Tag = "v" + Next + "-beta.6";
    private const string Prefix = "Squadock-" + Next + "-Windows-x64-UNSIGNED-BETA";
    private const string Asset = Prefix + "-Setup.exe";
    private const string Manifest = Prefix + ".update.json";
    private const string Signature = Prefix + ".update.sig";
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string Annotation = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Url = Repo + "/releases/download/" + Tag + "/" + Asset;
    private static readonly byte[] Installer = [1, 2, 3, 4];
    private static readonly BetaHelperIdentity Helper = new(2, new string('e',64));
    private static readonly ProtectedBetaInstallState State = new(Installed, 23, true, Helper);
    private readonly RSA _key = RSA.Create(3072);
    private sealed class Clock : TimeProvider
    { public override DateTimeOffset GetUtcNow() => new(2027, 1, 2, 14, 0, 0, TimeSpan.Zero); }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            // Every request should be anonymous even when sent to an asset redirect.
            Assert.Null(req.Headers.Authorization);
            Assert.False(req.Headers.Contains("Cookie"));
            Assert.False(req.Headers.Contains("Proxy-Authorization"));
            var response = respond(req);
            response.RequestMessage ??= req;
            return Task.FromResult(response);
        }
    }
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private byte[] SignedManifest(string commit = Commit, long serial = 24, string expires = "2027-01-03T13:00:00Z",
        string? installerHash = null, string? helperHash = null) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        schema = 2, repository = GitHubUpdate.Repository, channel = "beta", platform = "windows", architecture = "x64", version = Next,
        tag = Tag, release_id = 123, serial, source_commit = commit, issued_utc = "2027-01-02T13:00:00Z", expires_utc = expires,
        asset = Asset, url = Url, size = Installer.Length, sha256 = installerHash ?? Digest(Installer), payload_closure_sha256 = new string('d', 64), helper_protocol = 2, helper_bundle_sha256 = helperHash ?? Helper.ClosureSha256
    });
    private byte[] Sign(byte[] bytes) => _key.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
    private static HttpResponseMessage Content(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    private static HttpResponseMessage Redirect(string url)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Redirect); response.Headers.Location = new Uri(url); return response;
    }
    private static byte[] Json(object obj) => JsonSerializer.SerializeToUtf8Bytes(obj);
    private static object Release(byte[] manifest, byte[] signature, string tag = Tag, long id = 123,
        bool immutable = true, bool draft = false, bool prerelease = true, bool missingSignature = false,
        string? installerDigest = null, long? manifestSize = null, bool duplicateAsset = false)
    {
        string version = tag.StartsWith('v') && tag.Contains("-beta.", StringComparison.Ordinal) ? tag[1..tag.IndexOf("-beta.", StringComparison.Ordinal)] : Next;
        string prefix = "Squadock-" + version + "-Windows-x64-UNSIGNED-BETA";
        object Metadata(string name, byte[] data, long assetId, string? digest = null, long? size = null) => new
        {
            name, id = assetId, state = "uploaded", size = size ?? data.Length, digest = "sha256:" + (digest ?? Digest(data)),
            url = Api + "/releases/assets/" + assetId, browser_download_url = Repo + "/releases/download/" + tag + "/" + name
        };
        var assets = new List<object> { Metadata(prefix + "-Setup.exe", Installer, 100, installerDigest), Metadata(prefix + ".update.json", manifest, 101, size: manifestSize) };
        if (!missingSignature) assets.Add(Metadata(prefix + ".update.sig", signature, 102));
        if (duplicateAsset) assets.Add(Metadata(prefix + ".update.json", manifest, 103));
        return new { id, tag_name = tag, draft, prerelease, immutable, target_commitish = Commit,
            url = Api + "/releases/" + id, assets_url = Api + "/releases/" + id + "/assets", html_url = Repo + "/releases/tag/" + tag, assets };
    }
    private static byte[] Ref(string commit = Commit, bool annotated = false) => Json(new
    {
        @ref = "refs/tags/" + Tag, url = Api + "/git/refs/tags/" + Tag,
        @object = annotated ? new { sha = Annotation, type = "tag", url = Api + "/git/tags/" + Annotation } :
            new { sha = commit, type = "commit", url = Api + "/git/commits/" + commit }
    });
    private static byte[] Annotated(string commit = Commit) => Json(new
    {
        sha = Annotation, tag = Tag, url = Api + "/git/tags/" + Annotation,
        @object = new { sha = commit, type = "commit", url = Api + "/git/commits/" + commit }
    });
    private SignedBetaReleaseClient Client(Func<HttpRequestMessage, HttpResponseMessage> metadata,
        Func<HttpRequestMessage, HttpResponseMessage> installer, bool key = true, bool helper = true) => new(
            key ? new ReadOnlyMemory<byte>(_key.ExportSubjectPublicKeyInfo()) : (ReadOnlyMemory<byte>?)null, helper ? Helper : null, new Handler(metadata), new Handler(installer), new Clock());

    [Fact]
    public async Task ManualBaselineChecksExactImmutableReleaseMetadataWithoutFetchingInstaller()
    {
        byte[] manifest=SignedManifest(),signature=Sign(manifest);var calls=new List<string>();
        var expected=new BetaReleaseIdentity(Tag,123,Commit,new(Asset,new Uri(Url),Installer.Length));
        using var client=Client(req=>{string u=req.RequestUri!.AbsoluteUri;calls.Add(u);return u switch
        { var x when x==Api+"/releases/123"=>Content(Json(Release(manifest,signature))),var x when x==Api+"/git/ref/tags/"+Tag=>Content(Ref()),_=>throw new InvalidOperationException("Unexpected manual baseline request.")};},_=>throw new InvalidOperationException("Manual baseline must not fetch installer."));
        Assert.True(await client.VerifyBootstrapReleaseMetadataAsync(expected,manifest,signature,Digest(Installer)));
        Assert.Equal(new[]{Api+"/releases/123",Api+"/git/ref/tags/"+Tag},calls);
        calls.Clear();Assert.False(await client.VerifyBootstrapReleaseMetadataAsync(expected,manifest,signature.Append((byte)0).ToArray(),Digest(Installer)));Assert.Single(calls);
        using var missing=Client(_=>throw new InvalidOperationException("Missing pin must not request."),_=>throw new InvalidOperationException(),key:false);
        Assert.False(await missing.VerifyBootstrapReleaseMetadataAsync(expected,manifest,signature,Digest(Installer)));
        using var mutable=Client(_=>Content(Json(Release(manifest,signature,immutable:false))),_=>throw new InvalidOperationException());
        await Assert.ThrowsAsync<InvalidDataException>(()=>mutable.VerifyBootstrapReleaseMetadataAsync(expected,manifest,signature,Digest(Installer)));
    }

    [Fact]
    public async Task DisabledOrMissingBootstrapMakesNoRequestAndNoStateReadWhenDisabled()
    {
        HttpResponseMessage NoRequest(HttpRequestMessage _) => throw new InvalidOperationException("Unexpected request.");
        using var untrusted = Client(NoRequest, NoRequest, key: false);
        using var enrolled = Client(NoRequest, NoRequest);
        using var noHelper = Client(NoRequest, NoRequest, helper: false);
        using var output = new MemoryStream();
        ProtectedBetaInstallState NoRead() => throw new InvalidOperationException("Unexpected state read.");
        Assert.Null(await untrusted.DiscoverAndStageAsync(true, NoRead, output));
        Assert.Null(await noHelper.DiscoverAndStageAsync(true, NoRead, output));
        await Assert.ThrowsAsync<CryptographicException>(() => enrolled.DiscoverAndStageAsync(true, () => State with { HelperIdentity = new(2, new string('f',64)) }, output));
        Assert.Null(await enrolled.DiscoverAndStageAsync(false, NoRead, output));
        Assert.Null(await enrolled.DiscoverAndStageAsync(true, () => State with { BetaUpdatesOptedIn = false }, output));
        await Assert.ThrowsAsync<InvalidDataException>(() => enrolled.DiscoverAndStageAsync(true, () => State with { SerialFloor = 0 }, output));
        Assert.Equal(0, output.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiscoversImmutableTagAndStagesOnlyAfterAuthenticatedMetadata(bool annotated)
    {
        byte[] manifest = SignedManifest(), signature = Sign(manifest);
        var requests = new List<string>();
        using var client = Client(req =>
        {
            string url = req.RequestUri!.AbsoluteUri; requests.Add(url);
            if (url == GitHubUpdate.PublicReleasesEndpoint) return Content(Json(new[] { Release(manifest, signature) }));
            if (url == Api + "/git/ref/tags/" + Tag) return Content(Ref(annotated: annotated));
            if (url == Api + "/git/tags/" + Annotation) return Content(Annotated());
            if (url == Repo + "/releases/download/" + Tag + "/" + Manifest)
                return Redirect("https://objects.githubusercontent.com/manifest");
            if (url == "https://objects.githubusercontent.com/manifest") return Content(manifest);
            if (url == Repo + "/releases/download/" + Tag + "/" + Signature) return Content(signature);
            throw new InvalidOperationException("Unexpected metadata URL.");
        }, req =>
        {
            string url = req.RequestUri!.AbsoluteUri; requests.Add(url);
            Assert.Equal(Url, url);
            Assert.Contains(Repo + "/releases/download/" + Tag + "/" + Signature, requests);
            return Content(Installer);
        });
        using var output = new MemoryStream();
        var result = await client.DiscoverAndStageAsync(true, () => State, output);
        Assert.NotNull(result);
        Assert.Equal(Commit, result!.Identity.SourceCommit);
        Assert.Equal(24, result.Verified.Serial);
        Assert.Equal(new string('d', 64), result.Verified.PayloadClosureSha256);
        Assert.Equal(Helper.Protocol, result.Verified.HelperProtocol); Assert.Equal(Helper.ClosureSha256, result.Verified.HelperClosureSha256);
        Assert.Equal(manifest, result.ManifestBytes.ToArray());
        Assert.Equal(signature, result.SignatureBytes.ToArray());
        Assert.Equal(Installer, output.ToArray());
        Assert.Equal(0, output.Position);
        Assert.Equal(Url, requests.Last());
        Assert.Equal(annotated ? 7 : 6, requests.Count);
    }

    [Fact]
    public async Task NoNewerVersionNeverRequestsReleaseAssets()
    {
        var manifest = SignedManifest(); var signature = Sign(manifest);
        int requests = 0;
        using var client = Client(req =>
        {
            requests++; Assert.Equal(GitHubUpdate.PublicReleasesEndpoint, req.RequestUri!.AbsoluteUri);
            return Content(Json(new[] { Release(manifest, signature, tag: "v2027.1.11.0-beta.99"),
                Release(manifest, signature, tag: "v2027.1.20.0-beta.1", id: 124, draft: true),
                Release(manifest, signature, tag: "v2027.1.21.0-beta.1", id: 125, prerelease: false) }));
        }, _ => throw new InvalidOperationException("Unexpected installer."));
        using var destination = new MemoryStream();
        Assert.Null(await client.DiscoverAndStageAsync(true, () => State, destination));
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("mutable")]
    [InlineData("oversize")]
    [InlineData("duplicate")]
    [InlineData("higher-missing")]
    public async Task IncompleteOrUntrustedLatestReleaseNeverFallsBackOrFetchesAssets(string failure)
    {
        var manifest = SignedManifest(); var signature = Sign(manifest);
        var releases = failure switch
        {
            "missing" => new[] { Release(manifest, signature, missingSignature: true) },
            "mutable" => new[] { Release(manifest, signature, immutable: false) },
            "oversize" => new[] { Release(manifest, signature, manifestSize: SignedBetaUpdate.MaxManifestBytes + 1) },
            "duplicate" => new[] { Release(manifest, signature, duplicateAsset: true) },
            _ => new[] { Release(manifest, signature), Release(manifest, signature, tag: "v2027.1.13.0-beta.1", id: 124, missingSignature: true) }
        };
        int requests = 0;
        using var client = Client(req => { requests++; return Content(Json(releases)); },
            _ => throw new InvalidOperationException("Unexpected installer."));
        using var output = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => client.DiscoverAndStageAsync(true, () => State, output));
        Assert.Equal(1, requests);
        Assert.Equal(0, output.Length);
    }

    [Theory]
    [InlineData("serial")]
    [InlineData("expired")]
    [InlineData("commit")]
    [InlineData("installer-digest")]
    [InlineData("signature")]
    [InlineData("helper-mismatch")]
    [InlineData("manifest-digest")]
    [InlineData("metadata-redirect")]
    [InlineData("asset-redirect")]
    [InlineData("tag-mismatch")]
    public async Task TrustAndMetadataFailuresNeverFetchInstaller(string failure)
    {
        var manifest = failure switch
        {
            "serial" => SignedManifest(serial: 23),
            "expired" => SignedManifest(expires: "2027-01-02T14:00:00Z"),
            "commit" => SignedManifest(commit: Annotation),
            "installer-digest" => SignedManifest(installerHash: new string('a', 64)),
            "helper-mismatch" => SignedManifest(helperHash: new string('f',64)),
            _ => SignedManifest()
        };
        var signature = Sign(manifest);
        if (failure == "signature") signature[0] ^= 1;
        var released = Release(manifest, signature);
        int installs = 0;
        using var client = Client(req =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == GitHubUpdate.PublicReleasesEndpoint) return failure == "metadata-redirect" ? Redirect("https://evil.example/releases") : Content(Json(new[] { released }));
            if (url == Api + "/git/ref/tags/" + Tag) return Content(Ref(failure == "tag-mismatch" ? Annotation : Commit));
            if (url.EndsWith("/" + Manifest, StringComparison.Ordinal))
                return failure == "asset-redirect" ? Redirect("https://objects.githubusercontent.com.evil.example/manifest") :
                    Content(failure == "manifest-digest" ? manifest.Select((b, i) => i == 0 ? (byte)(b ^ 1) : b).ToArray() : manifest);
            if (url.EndsWith("/" + Signature, StringComparison.Ordinal)) return Content(signature);
            throw new InvalidOperationException("Unexpected metadata URL.");
        }, _ => { installs++; return Content(Installer); });
        using var output = new MemoryStream();
        Func<Task> stage = () => client.DiscoverAndStageAsync(true, () => State, output);
        if (failure is "signature" or "manifest-digest" or "helper-mismatch") await Assert.ThrowsAsync<CryptographicException>(stage);
        else if (failure == "metadata-redirect") await Assert.ThrowsAsync<HttpRequestException>(stage);
        else await Assert.ThrowsAsync<InvalidDataException>(stage);
        Assert.Equal(0, installs);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task OversizeListingAndDuplicateReleaseIdentityFailWithoutAssetRequests()
    {
        var manifest = SignedManifest(); var signature = Sign(manifest);
        foreach (byte[] reply in new byte[][] { new byte[2 * 1024 * 1024 + 1], Json(new[] { Release(manifest, signature), Release(manifest, signature) }) })
        {
            int requests = 0;
            using var client = Client(req => { requests++; return Content(reply); }, _ => throw new InvalidOperationException("Unexpected installer."));
            using var output = new MemoryStream();
            await Assert.ThrowsAsync<InvalidDataException>(() => client.DiscoverAndStageAsync(true, () => State, output));
            Assert.Equal(1, requests);
            Assert.Equal(0, output.Length);
        }
    }

    [Fact]
    public async Task InstallerHashMismatchOrStateChangeClearsStage()
    {
        var manifest = SignedManifest(); var signature = Sign(manifest);
        HttpResponseMessage Metadata(HttpRequestMessage req)
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == GitHubUpdate.PublicReleasesEndpoint) return Content(Json(new[] { Release(manifest, signature) }));
            if (url == Api + "/git/ref/tags/" + Tag) return Content(Ref());
            if (url.EndsWith("/" + Manifest, StringComparison.Ordinal)) return Content(manifest);
            if (url.EndsWith("/" + Signature, StringComparison.Ordinal)) return Content(signature);
            throw new InvalidOperationException("Unexpected metadata URL.");
        }
        using var output = new MemoryStream();
        using var wrong = Client(Metadata, _ => Content([1, 2, 3, 9]));
        await Assert.ThrowsAsync<CryptographicException>(() => wrong.DiscoverAndStageAsync(true, () => State, output));
        Assert.Equal(0, output.Length);
        bool changed = false;
        using var race = Client(Metadata, _ => { changed = true; return Content(Installer); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => race.DiscoverAndStageAsync(true,
            () => changed ? State with { SerialFloor = 24 } : State, output));
        Assert.Equal(0, output.Length);
    }
    public void Dispose() => _key.Dispose();
}
