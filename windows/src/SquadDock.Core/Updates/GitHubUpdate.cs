// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SquadDock.Core.Updates;

public sealed record UpdateAsset(string Name, Uri Url, long Size);
public sealed record UpdateCandidate(Version Version, UpdateAsset Manifest, UpdateAsset Signature, UpdateAsset Installer);
public enum UpdateStatus { NoStableRelease, UpToDate, NewReleaseWithoutInstaller, NewReleaseWithInstaller }
public sealed record UpdateCheck(UpdateStatus Status, Version? LatestVersion, UpdateCandidate? Candidate)
{
    public string Message => Status switch
    {
        UpdateStatus.NoStableRelease => "No stable release is published yet.",
        UpdateStatus.UpToDate => $"You're up to date (latest stable: {LatestVersion}).",
        UpdateStatus.NewReleaseWithoutInstaller => $"Version {LatestVersion} is available, but has no eligible update installer.",
        UpdateStatus.NewReleaseWithInstaller => $"Version {LatestVersion} is available. Signing approval is required before installation.",
        _ => "Update status unavailable."
    };
}
public sealed record StagedUpdate(Version Version, string InstallerPath, string Sha256);

/// <summary>Platform verification must establish Windows Authenticode trust, a pinned
/// publisher certificate, and a canonical embedded product/file version. No default
/// verifier permits any installer. A real Windows implementation is a release gate.</summary>
public interface IInstallerTrust
{
    Task<bool> IsTrustedAsync(string path, Version expectedVersion, CancellationToken cancellationToken);
}

public sealed class GitHubUpdate : IDisposable
{
    public const string Repository = "RaNd250/SquadDock";
    public const string ReleasesEndpoint = "https://api.github.com/repos/" + Repository + "/releases/latest";
    public const long MaxInstallerBytes = 512L * 1024 * 1024;
    private const int MaxMetadataBytes = 1024 * 1024;
    private const int MaxManifestBytes = 8192;
    private const int MaxSignatureBytes = 1024;
    private readonly HttpClient _http;
    private readonly RSA? _manifestKey;
    private readonly IInstallerTrust? _installerTrust;

    public GitHubUpdate(string? pinnedManifestPublicKeyPem = null, IInstallerTrust? installerTrust = null)
        : this(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false },
               pinnedManifestPublicKeyPem, installerTrust) { }

    internal GitHubUpdate(HttpMessageHandler handler, string? pinnedManifestPublicKeyPem, IInstallerTrust? installerTrust)
    {
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SquadDock-Update/1.0");
        _installerTrust = installerTrust;
        if (pinnedManifestPublicKeyPem is not null)
        {
            _manifestKey = RSA.Create();
            _manifestKey.ImportFromPem(pinnedManifestPublicKeyPem);
            if (_manifestKey.KeySize < 3072) throw new ArgumentException("Update signing key must be at least RSA-3072.");
        }
    }

    public bool CanStage => _manifestKey is not null && _installerTrust is not null;

    public static Version ParseVersion(string value)
    {
        if (!Regex.IsMatch(value, @"\A[0-9]{4}\.(?:[1-9]|1[0-2])\.(?:0|[1-9][0-9]{0,2})\.0\z",
                           RegexOptions.CultureInvariant) || !Version.TryParse(value, out var version) ||
            version.Major < 2000)
            throw new InvalidDataException("Invalid canonical SquadDock version.");
        return version;
    }

    /// <summary>Read-only update discovery. Never downloads release assets, including unsigned QA ZIPs.</summary>
    public async Task<UpdateCandidate?> CheckAsync(string runningVersion, CancellationToken ct = default)
        => (await ProbeAsync(runningVersion, ct)).Candidate;

    public async Task<UpdateCheck> ProbeAsync(string runningVersion, CancellationToken ct = default)
    {
        var current = ParseVersion(runningVersion);
        using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesEndpoint);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return new(UpdateStatus.NoStableRelease, null, null);
        response.EnsureSuccessStatusCode();
        EnsureResponseOrigin(response, new Uri(ReleasesEndpoint));
        var json = await ReadBoundedAsync(response, MaxMetadataBytes, null, ct);
        return ParseStatus(json, current);
    }

    internal static UpdateCandidate? ParseRelease(byte[] json, Version current) => ParseStatus(json, current).Candidate;

    internal static UpdateCheck ParseStatus(byte[] json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var release = doc.RootElement;
        RejectDuplicates(release);
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return new(UpdateStatus.NoStableRelease, null, null);
        var tag = release.GetProperty("tag_name").GetString() ?? throw new InvalidDataException("Missing release tag.");
        var version = ParseVersion(tag.StartsWith('v') ? tag[1..] : tag);
        if (version <= current) return new(UpdateStatus.UpToDate, version, null);
        var prefix = $"SquadDock-{version}-Windows-x64";
        var assets = release.GetProperty("assets").EnumerateArray().ToArray();
        UpdateAsset? Get(string name, long cap)
        {
            var matches = assets.Where(a => a.GetProperty("name").GetString() == name).ToArray();
            if (matches.Length == 0) return null;
            if (matches.Length != 1) throw new InvalidDataException("Duplicate release asset.");
            var a = matches[0];
            RejectDuplicates(a);
            var expected = $"https://github.com/{Repository}/releases/download/{tag}/{name}";
            if (a.GetProperty("browser_download_url").GetString() != expected)
                throw new InvalidDataException("Unexpected release asset location.");
            long size = a.GetProperty("size").GetInt64();
            if (size <= 0 || size > cap || a.GetProperty("state").GetString() != "uploaded")
                throw new InvalidDataException("Invalid asset metadata.");
            return new(name, new Uri(expected), size);
        }
        var manifest = Get(prefix + ".update.json", MaxManifestBytes);
        var signature = Get(prefix + ".update.sig", MaxSignatureBytes);
        var installer = Get(prefix + "-Setup.exe", MaxInstallerBytes);
        return manifest is null || signature is null || installer is null
            ? new(UpdateStatus.NewReleaseWithoutInstaller, version, null)
            : new(UpdateStatus.NewReleaseWithInstaller, version, new(version, manifest, signature, installer));
    }

    /// <summary>Explicit opt-in stages only a verified release; does not launch or replace anything.</summary>
    public async Task<StagedUpdate> StageAsync(UpdateCandidate candidate, string runningVersion, string stagingRoot,
        bool userApproved, CancellationToken ct = default)
    {
        if (!userApproved || !CanStage) throw new InvalidOperationException("Updates are not authorized or signing trust is not configured.");
        // Do not trust a candidate passed from UI; re-fetch authoritative metadata.
        var freshlyChecked = await CheckAsync(runningVersion, ct);
        if (freshlyChecked != candidate) throw new InvalidDataException("Release metadata has changed; check again.");
        var manifestBytes = await FetchBytesAsync(candidate.Manifest, MaxManifestBytes, ct);
        var signatureBytes = await FetchBytesAsync(candidate.Signature, MaxSignatureBytes, ct);
        if (!_manifestKey!.VerifyData(manifestBytes, signatureBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
            throw new CryptographicException("Untrusted update manifest.");
        using var signed = JsonDocument.Parse(manifestBytes);
        var m = signed.RootElement;
        RejectDuplicates(m);
        if (m.GetProperty("schema").GetInt32() != 1 ||
            m.GetProperty("repository").GetString() != Repository ||
            m.GetProperty("version").GetString() != candidate.Version.ToString() ||
            m.GetProperty("asset").GetString() != candidate.Installer.Name ||
            m.GetProperty("size").GetInt64() != candidate.Installer.Size)
            throw new InvalidDataException("Signed manifest does not match release.");
        var hash = m.GetProperty("sha256").GetString() ?? "";
        if (!Regex.IsMatch(hash, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant))
            throw new InvalidDataException("Invalid manifest hash.");

        // Caller supplies a trusted, app-owned LocalAppData update directory.
        Directory.CreateDirectory(stagingRoot);
        var directory = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, "download.pending");
        var installer = Path.Combine(directory, candidate.Installer.Name);
        try
        {
            using var response = await OpenAssetAsync(candidate.Installer, ct);
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await CopyBoundedAsync(response, stream, MaxInstallerBytes, candidate.Installer.Size, ct);
            byte[] actual;
            await using (var stream = File.OpenRead(temp)) actual = await SHA256.HashDataAsync(stream, ct);
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(hash), actual))
                throw new CryptographicException("Installer hash mismatch.");
            // File extension is necessary for some Authenticode validation APIs.
            File.Move(temp, installer);
            if (!await _installerTrust!.IsTrustedAsync(installer, candidate.Version, ct))
                throw new CryptographicException("Untrusted installer signature or version.");
            return new(candidate.Version, installer, hash);
        }
        catch
        {
            Directory.Delete(directory, recursive: true);
            throw;
        }
    }

    private async Task<byte[]> FetchBytesAsync(UpdateAsset asset, int limit, CancellationToken ct)
    {
        using var response = await OpenAssetAsync(asset, ct);
        return await ReadBoundedAsync(response, limit, asset.Size, ct);
    }

    private async Task<HttpResponseMessage> OpenAssetAsync(UpdateAsset asset, CancellationToken ct)
    {
        var uri = asset.Url;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            try
            {
                EnsureResponseOrigin(response, uri);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    var redirect = response.Headers.Location;
                    if (redirect is null || !redirect.IsAbsoluteUri || redirect.Scheme != "https" ||
                        !redirect.IsDefaultPort || redirect.UserInfo.Length != 0 || redirect.Fragment.Length != 0 ||
                        redirect.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                        throw new InvalidDataException("Unexpected release redirect.");
                    uri = redirect;
                    response.Dispose();
                    continue;
                }
                response.EnsureSuccessStatusCode();
                return response;
            }
            catch { response.Dispose(); throw; }
        }
        throw new InvalidDataException("Too many redirects.");
    }

    private static void EnsureResponseOrigin(HttpResponseMessage response, Uri expected)
    {
        if (response.RequestMessage?.RequestUri != expected)
            throw new InvalidDataException("Unexpected response origin.");
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, int limit, long? expected, CancellationToken ct)
    {
        using var stream = new MemoryStream();
        await CopyBoundedAsync(response, stream, limit, expected, ct);
        return stream.ToArray();
    }

    private static async Task CopyBoundedAsync(HttpResponseMessage response, Stream destination, long limit, long? expected, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is long length &&
            (length > limit || length < 0 || (expected.HasValue && length != expected)))
            throw new InvalidDataException("Unexpected content length.");
        await using var source = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[65536];
        long received = 0;
        int n;
        while ((n = await source.ReadAsync(buffer, ct)) != 0)
        {
            received += n;
            if (received > limit || (expected.HasValue && received > expected))
                throw new InvalidDataException("Response exceeds allowed size.");
            await destination.WriteAsync(buffer.AsMemory(0, n), ct);
        }
        if (expected.HasValue && received != expected) throw new InvalidDataException("Incomplete download.");
    }

    private static void RejectDuplicates(JsonElement element)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in element.EnumerateObject())
            if (!names.Add(prop.Name)) throw new InvalidDataException("Duplicate JSON field.");
    }

    public void Dispose()
    {
        _manifestKey?.Dispose();
        _http.Dispose();
    }
}
