// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SquadDock.Core.Updates;

/// <summary>Unprivileged download result; not an installation permit. A protected
/// helper must independently verify original signed bytes and staged content.</summary>
public sealed record StagedBetaRelease(BetaReleaseIdentity Identity, SignedBetaManifest Verified,
    ReadOnlyMemory<byte> ManifestBytes, ReadOnlyMemory<byte> SignatureBytes);

/// <summary>Opt-in only public release discovery. No credentials, cookies, account
/// data, external key enrollment, executable invocation or trust bypass. The
/// protected bootstrap supplies the SPKI and state reader independently of the feed.</summary>
public sealed class SignedBetaReleaseClient : IDisposable
{
    private const string ApiRoot = "https://api.github.com/repos/" + GitHubUpdate.Repository;
    private const string RepositoryRoot = "https://github.com/" + GitHubUpdate.Repository;
    private const int MaxListingBytes = 2 * 1024 * 1024;
    private const int MaxRefBytes = 64 * 1024;
    private readonly HttpClient _metadata;
    private readonly SignedBetaUpdate? _verifier;
    private sealed record DeclaredAsset(UpdateAsset Asset, string Digest);
    private sealed record Selection(Version Version, int BetaNumber, string Tag, long ReleaseId,
        string? AdvisoryCommit, DeclaredAsset Installer, DeclaredAsset Manifest, DeclaredAsset Signature);
    private static HttpClientHandler AnonymousHandler() => new() { AllowAutoRedirect = false, UseCookies = false,
        UseDefaultCredentials = false, Credentials = null, PreAuthenticate = false };

    public SignedBetaReleaseClient(ReadOnlyMemory<byte>? installedPinnedSpki, BetaHelperIdentity? enrolledHelper)
        : this(installedPinnedSpki, enrolledHelper, AnonymousHandler(), AnonymousHandler(), TimeProvider.System) { }

    internal SignedBetaReleaseClient(ReadOnlyMemory<byte>? installedPinnedSpki, BetaHelperIdentity? enrolledHelper,
        HttpMessageHandler metadataHandler, HttpMessageHandler installerHandler, TimeProvider clock)
    {
        _metadata = new HttpClient(metadataHandler) { Timeout = TimeSpan.FromMinutes(1) };
        _metadata.DefaultRequestHeaders.UserAgent.ParseAdd("Squadock-Beta-Update/2.0");
        try
        {
            if (installedPinnedSpki is { Length: > 0 } key && enrolledHelper is not null)
                _verifier = new SignedBetaUpdate(key.Span, enrolledHelper, installerHandler, clock);
            else installerHandler.Dispose();
        }
        catch { _metadata.Dispose(); throw; }
    }

    /// <summary>No network when opt-in or enrolled key is absent. Only the highest
    /// newer canonical beta is considered; no fallback to older or unsigned data
    /// if that candidate lacks immutable identity, manifest/signature or valid trust.
    /// A caller must own a fresh exclusive staging stream and discard it on failure.
    /// The protected state callback is read before network, before installer retrieval,
    /// and after staging, failing closed if consent, installed version or floor changed.</summary>
    public async Task<StagedBetaRelease?> DiscoverAndStageAsync(bool explicitOptIn,
        Func<ProtectedBetaInstallState> readProtectedState, Stream exclusiveStaging, CancellationToken ct = default)
    {
        if (!explicitOptIn || _verifier is null) return null;
        var state = readProtectedState();
        if (!state.BetaUpdatesOptedIn) return null;
        if (state.HelperIdentity is null || state.HelperIdentity != _verifier.EnrolledHelperIdentity)
            throw new CryptographicException("Protected enrolled helper identity changed; manual bootstrap required.");
        if (state.SerialFloor <= 0) throw new InvalidDataException("Invalid protected beta serial floor.");
        var installed = GitHubUpdate.ParseVersion(state.Version);
        if (!exclusiveStaging.CanRead || !exclusiveStaging.CanWrite || !exclusiveStaging.CanSeek ||
            exclusiveStaging.Length != 0 || exclusiveStaging.Position != 0)
            throw new InvalidOperationException("A fresh exclusive staging stream is required.");
        ct.ThrowIfCancellationRequested();
        try
        {
            Selection? selected;
            string commit;
            byte[] manifest, signature;
            // Bound all metadata and detached signature work, including response bodies.
            using (var metadataLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                metadataLifetime.CancelAfter(TimeSpan.FromMinutes(1));
                var token = metadataLifetime.Token;
                using var listing = await GetApiAsync(GitHubUpdate.PublicReleasesEndpoint, MaxListingBytes, token).ConfigureAwait(false);
                selected = SelectLatest(listing.RootElement, installed);
                if (selected is null) return null;
                commit = await ResolveCommitAsync(selected.Tag, token).ConfigureAwait(false);
                if (selected.AdvisoryCommit is string advisory && advisory != commit)
                    throw new InvalidDataException("Release target does not match exact tag commit.");
                manifest = await GetAssetAsync(selected.Manifest, SignedBetaUpdate.MaxManifestBytes, token).ConfigureAwait(false);
                signature = await GetAssetAsync(selected.Signature, SignedBetaUpdate.MaxSignatureBytes, token).ConfigureAwait(false);
            }
            var identity = new BetaReleaseIdentity(selected.Tag, selected.ReleaseId, commit, selected.Installer.Asset);
            RequireUnchangedState(state, readProtectedState);
            // No request for the installer asset is made before the signed manifest
            // is validated and cross-checked against immutable public metadata.
            var verified = _verifier.Verify(manifest, signature, identity, state.Version, state.SerialFloor);
            if (verified.Sha256 != selected.Installer.Digest)
                throw new InvalidDataException("Installer metadata digest differs from signed manifest.");
            var staged = await _verifier.VerifyAndStageAsync(manifest, signature, identity, state.Version,
                state.SerialFloor, exclusiveStaging, true, ct).ConfigureAwait(false);
            RequireUnchangedState(state, readProtectedState);
            var final = _verifier.Verify(manifest, signature, identity, state.Version, state.SerialFloor);
            if (final != staged || final != verified) throw new CryptographicException("Beta manifest changed during staging.");
            ct.ThrowIfCancellationRequested();
            return new(identity, final, manifest, signature);
        }
        catch
        {
            // Exclusive stream belongs to the caller, which must discard on failure.
            try { exclusiveStaging.SetLength(0); exclusiveStaging.Position = 0; } catch (IOException) { }
            throw;
        }
    }

    /// <summary>Manual first-enrollment only: independently verify the exact
    /// existing public immutable release and its asset digests/tag. No newer-
    /// version discovery, no installer download, no local file determines trust.
    /// The caller still verifies pinned signature, exact installed closure and
    /// retained installer under explicit manual owner authorization.</summary>
    public async Task<bool> VerifyBootstrapReleaseMetadataAsync(BetaReleaseIdentity expected,ReadOnlyMemory<byte> exactManifest,
        ReadOnlyMemory<byte> exactSignature,string expectedSignedInstallerSha256,CancellationToken ct=default)
    {
        if(_verifier is null||expected.ReleaseId<=0||exactManifest.Length is <1 or >SignedBetaUpdate.MaxManifestBytes||
            exactSignature.Length is <1 or >SignedBetaUpdate.MaxSignatureBytes||!JournalArtifact.IsDigest(expectedSignedInstallerSha256))return false;
        byte[] manifest=exactManifest.ToArray(),signature=exactSignature.ToArray();
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);lifetime.CancelAfter(TimeSpan.FromMinutes(1));var token=lifetime.Token;
        using var release=await GetApiAsync(ApiRoot+"/releases/"+expected.ReleaseId.ToString(CultureInfo.InvariantCulture),MaxListingBytes,token).ConfigureAwait(false);
        CheckObject(release.RootElement);
        // Reuse exactly the normal immutable asset parser, but constrain the
        // input to the single independently fetched release ID, not a list or
        // candidate selected by caller metadata. A zero baseline is not an
        // ordinary update serial floor and cannot authorize an installation.
        using var single=JsonDocument.Parse("["+release.RootElement.GetRawText()+"]");
        var selected=SelectLatest(single.RootElement,new Version(0,0,0,0));
        if(selected is null||selected.ReleaseId!=expected.ReleaseId||selected.Tag!=expected.Tag||selected.Installer.Asset!=expected.Installer||
            selected.Installer.Digest!=expectedSignedInstallerSha256||selected.Manifest.Digest!=JournalArtifact.Digest(manifest)||selected.Signature.Digest!=JournalArtifact.Digest(signature))return false;
        string source=await ResolveCommitAsync(selected.Tag,token).ConfigureAwait(false);
        return source==expected.SourceCommit&&(selected.AdvisoryCommit is null||selected.AdvisoryCommit==source);
    }

    private static void RequireUnchangedState(ProtectedBetaInstallState expected, Func<ProtectedBetaInstallState> readProtectedState)
    {
        if (readProtectedState() != expected) throw new InvalidOperationException("Protected beta state changed; check again.");
    }

    private static Selection? SelectLatest(JsonElement listing, Version installed)
    {
        if (listing.ValueKind != JsonValueKind.Array || listing.GetArrayLength() > 30)
            throw new InvalidDataException("Invalid release listing bounds.");
        JsonElement? best = null;
        Version? bestVersion = null;
        int bestBeta = 0;
        var seenTags = new HashSet<string>(StringComparer.Ordinal);
        var seenIds = new HashSet<long>();
        foreach (var release in listing.EnumerateArray())
        {
            CheckObject(release);
            if (release.GetProperty("draft").GetBoolean() || !release.GetProperty("prerelease").GetBoolean()) continue;
            string tag = Text(release, "tag_name");
            var match = Regex.Match(tag, @"\Av([0-9]{4}\.[0-9]{1,2}\.[0-9]{1,3}\.0)-beta\.([1-9][0-9]{0,5})\z", RegexOptions.CultureInvariant);
            if (!match.Success) continue;
            Version version;
            try { version = GitHubUpdate.ParseVersion(match.Groups[1].Value); }
            catch (InvalidDataException) { continue; }
            if (version <= installed) continue;
            int beta = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            long id = release.GetProperty("id").GetInt64();
            if (id <= 0 || !seenTags.Add(tag) || !seenIds.Add(id)) throw new InvalidDataException("Ambiguous beta release identity.");
            if (bestVersion is null || version > bestVersion || (version == bestVersion && beta > bestBeta))
            { best = release; bestVersion = version; bestBeta = beta; }
        }
        if (best is null || bestVersion is null) return null;
        var selected = best.Value;
        var releaseId = selected.GetProperty("id").GetInt64();
        var selectedTag = Text(selected, "tag_name");
        string releaseApi = ApiRoot + "/releases/" + releaseId.ToString(CultureInfo.InvariantCulture);
        if (!selected.TryGetProperty("immutable", out var immutable) || immutable.ValueKind != JsonValueKind.True ||
            Text(selected, "url") != releaseApi || Text(selected, "assets_url") != releaseApi + "/assets" ||
            Text(selected, "html_url") != RepositoryRoot + "/releases/tag/" + selectedTag)
            throw new InvalidDataException("Beta must use exact immutable release metadata.");
        // target_commitish can be an advisory branch name even when an existing tag
        // is used. If it is a full SHA, verify consistency with the resolved tag.
        string target = Text(selected, "target_commitish");
        string? advisory = IsSha(target) ? target : null;
        if (target.Length is < 1 or > 256) throw new InvalidDataException("Invalid release target.");
        var assets = selected.GetProperty("assets");
        if (assets.ValueKind != JsonValueKind.Array || assets.GetArrayLength() > 100)
            throw new InvalidDataException("Invalid beta asset listing bounds.");
        var byName = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var assetIds = new HashSet<long>();
        foreach (var asset in assets.EnumerateArray())
        {
            CheckObject(asset);
            var assetId = asset.GetProperty("id").GetInt64();
            if (assetId <= 0 || !assetIds.Add(assetId) || !byName.TryAdd(Text(asset, "name"), asset))
                throw new InvalidDataException("Ambiguous beta asset metadata.");
        }
        DeclaredAsset Exact(string name, long cap)
        {
            if (!byName.TryGetValue(name, out var asset)) throw new InvalidDataException("Signed beta release assets are incomplete.");
            string url = RepositoryRoot + "/releases/download/" + selectedTag + "/" + name;
            string api = ApiRoot + "/releases/assets/" + asset.GetProperty("id").GetInt64().ToString(CultureInfo.InvariantCulture);
            long size = asset.GetProperty("size").GetInt64();
            string digest = Text(asset, "digest");
            if (Text(asset, "url") != api || Text(asset, "browser_download_url") != url || Text(asset, "state") != "uploaded" ||
                size <= 0 || size > cap || !Regex.IsMatch(digest, @"\Asha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant))
                throw new InvalidDataException("Invalid beta asset metadata.");
            return new(new(name, new Uri(url), size), digest[7..]);
        }
        string prefix = "Squadock-" + bestVersion + "-Windows-x64-UNSIGNED-BETA";
        return new(bestVersion, bestBeta, selectedTag, releaseId, advisory,
            Exact(prefix + "-Setup.exe", GitHubUpdate.MaxInstallerBytes),
            Exact(prefix + ".update.json", SignedBetaUpdate.MaxManifestBytes),
            Exact(prefix + ".update.sig", SignedBetaUpdate.MaxSignatureBytes));
    }

    private async Task<string> ResolveCommitAsync(string tag, CancellationToken ct)
    {
        string reference = "refs/tags/" + tag;
        string url = ApiRoot + "/git/ref/tags/" + tag;
        using var doc = await GetApiAsync(url, MaxRefBytes, ct).ConfigureAwait(false);
        var root = doc.RootElement;
        CheckObject(root);
        if (Text(root, "ref") != reference || Text(root, "url") != ApiRoot + "/git/refs/tags/" + tag)
            throw new InvalidDataException("Unexpected beta tag reference.");
        var obj = root.GetProperty("object");
        CheckObject(obj);
        string sha = Text(obj, "sha");
        string type = Text(obj, "type");
        if (!IsSha(sha)) throw new InvalidDataException("Invalid beta tag SHA.");
        if (type == "commit") return ExactCommit(obj);
        if (type != "tag" || Text(obj, "url") != ApiRoot + "/git/tags/" + sha)
            throw new InvalidDataException("Unexpected beta tag object.");
        // One annotated tag dereference only; no arbitrary object chains.
        using var annotated = await GetApiAsync(ApiRoot + "/git/tags/" + sha, MaxRefBytes, ct).ConfigureAwait(false);
        var tagObject = annotated.RootElement;
        CheckObject(tagObject);
        if (Text(tagObject, "sha") != sha || Text(tagObject, "tag") != tag || Text(tagObject, "url") != ApiRoot + "/git/tags/" + sha)
            throw new InvalidDataException("Unexpected annotated beta tag.");
        return ExactCommit(tagObject.GetProperty("object"));
    }

    private static string ExactCommit(JsonElement obj)
    {
        CheckObject(obj);
        string sha = Text(obj, "sha");
        if (!IsSha(sha) || Text(obj, "type") != "commit" || Text(obj, "url") != ApiRoot + "/git/commits/" + sha)
            throw new InvalidDataException("Unexpected beta commit identity.");
        return sha;
    }

    private async Task<JsonDocument> GetApiAsync(string url, int cap, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await _metadata.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        CheckOrigin(response, request.RequestUri!);
        response.EnsureSuccessStatusCode(); // metadata redirects are never accepted
        return JsonDocument.Parse(await ReadBoundedAsync(response, cap, null, ct).ConfigureAwait(false), new JsonDocumentOptions { MaxDepth = 16 });
    }

    private async Task<byte[]> GetAssetAsync(DeclaredAsset asset, int cap, CancellationToken ct)
    {
        var uri = asset.Asset.Url;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await _metadata.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            CheckOrigin(response, uri);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var redirect = response.Headers.Location;
                if (redirect is null || !redirect.IsAbsoluteUri || redirect.Scheme != "https" || !redirect.IsDefaultPort ||
                    redirect.UserInfo.Length != 0 || redirect.Fragment.Length != 0 ||
                    redirect.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new InvalidDataException("Unexpected beta manifest redirect.");
                uri = redirect;
                continue;
            }
            response.EnsureSuccessStatusCode();
            byte[] bytes = await ReadBoundedAsync(response, cap, asset.Asset.Size, ct).ConfigureAwait(false);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), Convert.FromHexString(asset.Digest)))
                throw new CryptographicException("Beta manifest/signature metadata digest mismatch.");
            return bytes;
        }
        throw new InvalidDataException("Too many beta manifest redirects.");
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, int cap, long? expected, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is long length && (length < 0 || length > cap || (expected.HasValue && length != expected)))
            throw new InvalidDataException("Unexpected beta metadata content length.");
        using var result = new MemoryStream();
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        byte[] buffer = new byte[16384];
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
        {
            if (result.Length + read > cap || (expected.HasValue && result.Length + read > expected.Value))
                throw new InvalidDataException("Beta metadata exceeds size limit.");
            result.Write(buffer, 0, read);
        }
        if (result.Length == 0 || (expected.HasValue && result.Length != expected.Value))
            throw new InvalidDataException("Incomplete beta metadata.");
        return result.ToArray();
    }

    private static void CheckOrigin(HttpResponseMessage response, Uri expected)
    {
        if (response.RequestMessage?.RequestUri != expected) throw new InvalidDataException("Unexpected beta metadata origin.");
    }
    private static bool IsSha(string sha) => Regex.IsMatch(sha, @"\A[0-9a-f]{40}\z", RegexOptions.CultureInvariant) && sha.Any(c => c != '0');
    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString() ?? throw new InvalidDataException("Missing beta metadata field.");
    private static void CheckObject(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid beta metadata object.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in element.EnumerateObject()) if (!names.Add(prop.Name)) throw new InvalidDataException("Duplicate beta metadata field.");
    }
    public void Dispose() { _metadata.Dispose(); _verifier?.Dispose(); }
}
