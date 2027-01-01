// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using SquadDock.Core.Updates;
using Xunit;

namespace SquadDock.Core.Tests.Updates;

public class GitHubUpdateTests
{
    private const string Running = "2027.1.9.0";
    private const string Next = "2027.1.10.0";
    private const string Prefix = "Squadock-" + Next + "-Windows-x64";
    private static readonly byte[] Installer = [1, 2, 3, 4];
    private static byte[] Manifest(string version = Next, string repository = GitHubUpdate.Repository) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        schema = 1, repository, version,
        asset = Prefix + "-Setup.exe", size = Installer.Length,
        sha256 = Convert.ToHexString(SHA256.HashData(Installer)).ToLowerInvariant()
    });
    private static byte[] Release(int signatureSize = 384, bool draft = false, bool prerelease = false,
        string host = "github.com", long? size = null, bool includeInstaller = true, string repository = GitHubUpdate.Repository, int? manifestSize = null)
    {
        var names = new[] { Prefix + ".update.json", Prefix + ".update.sig", Prefix + "-Setup.exe" };
        var sizes = new[] { (long)(manifestSize ?? Manifest().Length), signatureSize, size ?? Installer.Length };
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            draft, prerelease, tag_name = "v" + Next,
            assets = names.Take(includeInstaller ? 3 : 2).Select((name, i) => new
            {
                name, size = sizes[i], state = "uploaded",
                browser_download_url = $"https://{host}/{repository}/releases/download/v{Next}/{name}"
            })
        });
    }

    [Theory]
    [InlineData("2027.01.10.0")]
    [InlineData("2027.1.010.0")]
    [InlineData("2027.13.1.0")]
    [InlineData("2027.1.1.1")]
    [InlineData("2027.1.1.0-beta")]
    [InlineData("2027.1.1.0\n")]
    public void RejectsNonCanonicalVersions(string version) => Assert.Throws<InvalidDataException>(() => GitHubUpdate.ParseVersion(version));

    [Fact]
    public void ComparesNumericallyAndSkipsDraftsOrMissingInstaller()
    {
        var current = GitHubUpdate.ParseVersion(Running);
        Assert.Equal(Next, GitHubUpdate.ParseRelease(Release(), current)!.Version.ToString());
        Assert.Null(GitHubUpdate.ParseRelease(Release(draft: true), current));
        Assert.Null(GitHubUpdate.ParseRelease(Release(prerelease: true), current));
        Assert.Null(GitHubUpdate.ParseRelease(Release(includeInstaller: false), current));
        Assert.Null(GitHubUpdate.ParseRelease(Release(), GitHubUpdate.ParseVersion(Next)));
        Assert.Throws<InvalidDataException>(() => GitHubUpdate.ParseRelease(Release(host: "github.com.evil.example"), current));
        Assert.Throws<InvalidDataException>(() => GitHubUpdate.ParseRelease(Release(size: GitHubUpdate.MaxInstallerBytes + 1), current));
    }

    [Fact]
    public void OldTwoDAssetNamesAreNotEligibleForNewBrandUpdate()
    {
        var old = System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(Release()).Replace("Squadock-", "SquadDock-", StringComparison.Ordinal));
        var status = GitHubUpdate.ParseStatus(old, GitHubUpdate.ParseVersion(Running));
        Assert.Equal(UpdateStatus.NewReleaseWithoutInstaller, status.Status);
        Assert.Null(status.Candidate);
    }

    [Fact]
    public void DiscoveryStatusDistinguishesStableAvailabilityWithoutDeclaringTrust()
    {
        var current = GitHubUpdate.ParseVersion(Running);
        Assert.Equal(UpdateStatus.NoStableRelease, GitHubUpdate.ParseStatus(Release(draft: true), current).Status);
        Assert.Equal(UpdateStatus.NoStableRelease, GitHubUpdate.ParseStatus(Release(prerelease: true), current).Status);
        Assert.Equal(UpdateStatus.UpToDate, GitHubUpdate.ParseStatus(Release(), GitHubUpdate.ParseVersion(Next)).Status);
        var unsigned = GitHubUpdate.ParseStatus(Release(includeInstaller: false), current);
        Assert.Equal(UpdateStatus.NewReleaseWithoutInstaller, unsigned.Status);
        Assert.Null(unsigned.Candidate);
        Assert.Equal(UpdateStatus.NewReleaseWithInstaller, GitHubUpdate.ParseStatus(Release(), current).Status);
    }

    [Theory]
    [InlineData("RaNd250/SquadDock")]
    [InlineData("RaNd250/SQUADOCK")]
    [InlineData("RaNd250/squadock-extra")]
    [InlineData("OtherOwner/squadock")]
    [InlineData("RaNd250/squadock%2f..")]
    public void RejectsNonCanonicalRepositoryAssetPaths(string repository)
    {
        Assert.Equal("https://api.github.com/repos/RaNd250/squadock/releases/latest", GitHubUpdate.ReleasesEndpoint);
        var current = GitHubUpdate.ParseVersion(Running);
        Assert.Throws<InvalidDataException>(() => GitHubUpdate.ParseRelease(Release(repository: repository), current));
    }

    [Fact]
    public async Task RejectsMetadataRedirectInsteadOfFollowingFormerRepository()
    {
        using var rsa = RSA.Create(3072);
        using var updater = new GitHubUpdate(new Handler(true, rsa, metadataRedirect: true), null, null);
        await Assert.ThrowsAsync<HttpRequestException>(() => updater.ProbeAsync(Running));
    }

    [Fact]
    public async Task RejectsCorrectlySignedManifestForLegacyRepositoryBeforeInstallerDownload()
    {
        using var rsa = RSA.Create(3072);
        var handler = new Handler(true, rsa, body: Manifest(repository: "RaNd250/SquadDock"));
        using var updater = new GitHubUpdate(handler, rsa.ExportSubjectPublicKeyInfoPem(), new Trust(true));
        var candidate = (await updater.CheckAsync(Running))!;
        await Assert.ThrowsAsync<InvalidDataException>(() => updater.StageAsync(candidate, Running, "unused", true));
        Assert.Equal(0, handler.InstallerRequests);
    }

    private sealed class Handler(bool validSignature, RSA signer, byte[]? body = null, bool badRedirect = false, bool badInstaller = false, bool metadataRedirect = false)
        : HttpMessageHandler
    {
        public int InstallerRequests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!.AbsoluteUri;
            byte[] bytes;
            if (uri == GitHubUpdate.ReleasesEndpoint)
            {
                if (metadataRedirect)
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.MovedPermanently) { RequestMessage = request };
                    redirect.Headers.Location = new Uri("https://api.github.com/repos/RaNd250/SquadDock/releases/latest");
                    return Task.FromResult(redirect);
                }
                bytes = Release(manifestSize: body?.Length);
            }
            else if (uri.EndsWith(".update.json")) bytes = body ?? Manifest();
            else if (uri.EndsWith(".update.sig"))
            {
                bytes = signer.SignData(body ?? Manifest(), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
                if (!validSignature) bytes[0] ^= 0x80;
            }
            else if (uri.EndsWith("-Setup.exe"))
            {
                InstallerRequests++;
                if (badRedirect)
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Redirect) { RequestMessage = request };
                    redirect.Headers.Location = new Uri("https://evil.example/installer.exe");
                    return Task.FromResult(redirect);
                }
                bytes = badInstaller ? [4, 3, 2, 1] : Installer;
            }
            else throw new Exception("Unexpected URL: " + uri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request, Content = new ByteArrayContent(bytes)
            });
        }
    }
    private sealed class Trust(bool valid) : IInstallerTrust
    {
        public Task<bool> IsTrustedAsync(string path, Version expectedVersion, CancellationToken cancellationToken)
            => Task.FromResult(valid);
    }

    [Theory]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(true, true, false, true)]
    public async Task RejectsSignatureFailurePublisherFailureRedirectAndHashMismatch(bool signature, bool trust, bool redirect, bool badInstaller)
    {
        using var rsa = RSA.Create(3072);
        var handler = new Handler(signature, rsa, badRedirect: redirect, badInstaller: badInstaller);
        using var updater = new GitHubUpdate(handler, rsa.ExportSubjectPublicKeyInfoPem(), new Trust(trust));
        var candidate = (await updater.CheckAsync(Running))!;
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => updater.StageAsync(candidate, Running, directory, true));
            if (!signature) Assert.Equal(0, handler.InstallerRequests);
            Assert.False(Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any());
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task StagesOnlyAfterExplicitApprovalAndTrustedManifest()
    {
        using var rsa = RSA.Create(3072);
        var handler = new Handler(true, rsa);
        using var updater = new GitHubUpdate(handler, rsa.ExportSubjectPublicKeyInfoPem(), new Trust(true));
        var candidate = (await updater.CheckAsync(Running))!;
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => updater.StageAsync(candidate, Running, directory, false));
            Assert.Equal(0, handler.InstallerRequests);
            var staged = await updater.StageAsync(candidate, Running, directory, true);
            Assert.Equal(Installer, File.ReadAllBytes(staged.InstallerPath));
            Assert.Equal(Next, staged.Version.ToString());
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsWrongManifestVersionOrUnknownSigningKeyBeforeDownload(bool wrongVersion)
    {
        using var trusted = RSA.Create(3072);
        using var unknown = RSA.Create(3072);
        var handler = new Handler(true, wrongVersion ? trusted : unknown,
            body: wrongVersion ? Manifest("2027.1.11.0") : null);
        using var updater = new GitHubUpdate(handler, trusted.ExportSubjectPublicKeyInfoPem(), new Trust(true));
        var candidate = (await updater.CheckAsync(Running))!;
        await Assert.ThrowsAnyAsync<Exception>(() => updater.StageAsync(candidate, Running, "unused", true));
        Assert.Equal(0, handler.InstallerRequests);
    }

    [Fact]
    public async Task UnconfiguredTrustNeverDownloadsInstaller()
    {
        using var rsa = RSA.Create(3072);
        var handler = new Handler(true, rsa);
        using var updater = new GitHubUpdate(handler, null, null);
        var candidate = (await updater.CheckAsync(Running))!;
        Assert.False(updater.CanStage);
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.StageAsync(candidate, Running, "unused", true));
        Assert.Equal(0, handler.InstallerRequests);
    }
}
