// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SquadDock.Core.Updates;

/// <summary>Expected identity from a public GitHub prerelease lookup. This is
/// untrusted metadata until independently matched by a verified schema 2 manifest.</summary>
public sealed record BetaReleaseIdentity(string Tag, long ReleaseId, string SourceCommit, UpdateAsset Installer);

/// <summary>Data authenticated by the pinned release key. This record itself is
/// not evidence of trust; an installer helper must reverify the actual signed bytes.</summary>
public sealed record SignedBetaManifest(Version Version, int BetaNumber, string Tag, long ReleaseId,
    long Serial, string SourceCommit, DateTimeOffset IssuedUtc, DateTimeOffset ExpiresUtc,
    UpdateAsset Installer, string Sha256, string PayloadClosureSha256, int HelperProtocol, string HelperClosureSha256);

/// <summary>Identity of the separately installed fixed protected helper, supplied
/// only from independently trusted enrollment state (or the reviewed manual
/// bootstrap), never from the update feed or arbitrary IPC.</summary>
public sealed record BetaHelperIdentity(int Protocol, string ClosureSha256)
{
    public const int CurrentProtocol = 2;
    public bool IsValid => Protocol == CurrentProtocol && ClosureSha256 is not null &&
        Regex.IsMatch(ClosureSha256, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant) && ClosureSha256.Any(c => c != '0');
}

/// <summary>In-process results from a future trusted manual enrollment helper.
/// Never deserialize these decisions from caller IPC, a feed, or user-writable
/// preferences. Verify journal absence and protected bootstrap identity under the
/// same machine maintenance/initialization lock, not from an untrusted marker.</summary>
public sealed record BetaBootstrapEnrollmentAuthorization(bool ExplicitManualEnrollmentApproved,
    bool ProtectedJournalAbsent, bool VerifiedProtectedBootstrapIdentity, bool ImmutableGitHubReleaseVerified,
    string IndependentlyVerifiedPinSha256, BetaHelperIdentity IndependentlyVerifiedHelperIdentity);

/// <summary>
/// Separate beta-channel verification and bounded staging foundation. No installer
/// launch, registry edits, elevation, trust enrollment, or stable-channel changes.
/// The trusted bootstrap must supply the pinned SPKI from installed protected code,
/// never from release metadata. The caller must enforce a protected, monotonic
/// installed serial floor and supply a new, exclusively owned staging stream.
/// </summary>
public sealed class SignedBetaUpdate : IDisposable
{
    public const int MaxManifestBytes = 8192;
    public const int MaxSignatureBytes = 1024;
    public static readonly TimeSpan MaxManifestLifetime = TimeSpan.FromDays(180);
    private static readonly string[] Fields = ["schema", "repository", "channel", "platform", "architecture",
        "version", "tag", "release_id", "serial", "source_commit", "issued_utc", "expires_utc", "asset", "url", "size", "sha256", "payload_closure_sha256", "helper_protocol", "helper_bundle_sha256"];
    private readonly RSA _key;
    private readonly string _compiledPinFingerprint;
    private readonly bool _canonicalCompiledPin;
    private readonly HttpClient _http;
    private readonly TimeProvider _clock;

    public BetaHelperIdentity EnrolledHelperIdentity { get; }

    public SignedBetaUpdate(ReadOnlySpan<byte> pinnedSubjectPublicKeyInfo, BetaHelperIdentity enrolledHelper)
        : this(pinnedSubjectPublicKeyInfo, enrolledHelper, new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false,
            UseDefaultCredentials = false }, TimeProvider.System) { }

    internal SignedBetaUpdate(ReadOnlySpan<byte> pinnedSubjectPublicKeyInfo, BetaHelperIdentity enrolledHelper,
        HttpMessageHandler handler, TimeProvider clock)
    {
        if (enrolledHelper is null || !enrolledHelper.IsValid)
        { handler.Dispose(); throw new InvalidDataException("Invalid or unsupported enrolled beta helper identity."); }
        EnrolledHelperIdentity = enrolledHelper;
        _key = RSA.Create();
        try
        {
            _key.ImportSubjectPublicKeyInfo(pinnedSubjectPublicKeyInfo, out int consumed);
            if (consumed != pinnedSubjectPublicKeyInfo.Length || _key.KeySize is < 3072 or > 8192)
                throw new CryptographicException("Invalid pinned beta release key.");
            _compiledPinFingerprint = Convert.ToHexString(SHA256.HashData(pinnedSubjectPublicKeyInfo)).ToLowerInvariant();
            _canonicalCompiledPin = CryptographicOperations.FixedTimeEquals(pinnedSubjectPublicKeyInfo, _key.ExportSubjectPublicKeyInfo());
        }
        catch { _key.Dispose(); handler.Dispose(); throw; }
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Squadock-Beta-Update/2.0");
        _clock = clock;
    }

    public SignedBetaManifest Verify(ReadOnlySpan<byte> manifestBytes, ReadOnlySpan<byte> signatureBytes,
        BetaReleaseIdentity expected, string installedVersion, long installedSerialFloor)
        => VerifyCore(manifestBytes, signatureBytes, expected, installedVersion, installedSerialFloor, sameVersionBootstrap: false);

    private SignedBetaManifest VerifyCore(ReadOnlySpan<byte> manifestBytes, ReadOnlySpan<byte> signatureBytes,
        BetaReleaseIdentity expected, string installedVersion, long installedSerialFloor, bool sameVersionBootstrap)
    {
        if (manifestBytes.Length is < 1 or > MaxManifestBytes || signatureBytes.Length > MaxSignatureBytes ||
            signatureBytes.Length != _key.KeySize / 8)
            throw new CryptographicException("Untrusted beta update manifest.");
        // Take an owned snapshot: the same authenticated bytes must be parsed even
        // if caller-supplied memory is modified while verification is in progress.
        byte[] authenticated = manifestBytes.ToArray();
        if (!_key.VerifyData(authenticated, signatureBytes.ToArray(), HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
            throw new CryptographicException("Untrusted beta update manifest.");
        // Authenticate the exact bytes before interpreting any JSON fields.
        try
        {
            using var doc = JsonDocument.Parse(authenticated, new JsonDocumentOptions { MaxDepth = 2 });
            var m = doc.RootElement;
            if (m.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid beta manifest shape.");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prop in m.EnumerateObject())
                if (!Fields.Contains(prop.Name, StringComparer.Ordinal) || !names.Add(prop.Name))
                    throw new InvalidDataException("Unexpected or duplicate beta manifest field.");
            if (names.Count != Fields.Length) throw new InvalidDataException("Missing beta manifest field.");
            string Text(string name) => m.GetProperty(name).GetString() ?? throw new InvalidDataException("Invalid beta manifest value.");
            if (m.GetProperty("schema").GetInt32() != 2 || Text("repository") != GitHubUpdate.Repository ||
                Text("channel") != "beta" || Text("platform") != "windows" || Text("architecture") != "x64")
                throw new InvalidDataException("Invalid beta release scope.");
            var version = GitHubUpdate.ParseVersion(Text("version"));
            var compiledOrInstalled = GitHubUpdate.ParseVersion(installedVersion);
            if (sameVersionBootstrap ? version != compiledOrInstalled : version <= compiledOrInstalled)
                throw new InvalidDataException(sameVersionBootstrap ? "Bootstrap manifest must match the exact compiled version." : "Beta update is not newer.");
            string tag = Text("tag");
            var match = Regex.Match(tag, @"\Av" + Regex.Escape(version.ToString()) + @"-beta\.([1-9][0-9]{0,5})\z", RegexOptions.CultureInvariant);
            if (!match.Success || tag != expected.Tag) throw new InvalidDataException("Invalid beta release tag.");
            int beta = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            long releaseId = m.GetProperty("release_id").GetInt64();
            long serial = m.GetProperty("serial").GetInt64();
            // A zero floor is legal only inside the separately authorized first
            // manual bootstrap. A normal verifier must not turn missing enrollment
            // or lost protected state into a permissive anti-replay floor.
            if (releaseId <= 0 || releaseId != expected.ReleaseId ||
                (sameVersionBootstrap ? installedSerialFloor != 0 : installedSerialFloor <= 0) || serial <= installedSerialFloor)
                throw new InvalidDataException("Invalid or replayed beta release identity.");
            string commit = Text("source_commit");
            if (!Regex.IsMatch(commit, @"\A[0-9a-f]{40}\z", RegexOptions.CultureInvariant) || commit.All(c => c == '0') || commit != expected.SourceCommit)
                throw new InvalidDataException("Invalid beta source commit.");
            var issued = ParseUtc(Text("issued_utc"));
            var expires = ParseUtc(Text("expires_utc"));
            var now = _clock.GetUtcNow();
            if (issued > now || expires <= now || expires <= issued || expires - issued > MaxManifestLifetime)
                throw new InvalidDataException("Beta manifest is not currently valid.");
            string asset = $"Squadock-{version}-Windows-x64-UNSIGNED-BETA-Setup.exe";
            string url = $"https://github.com/{GitHubUpdate.Repository}/releases/download/{tag}/{asset}";
            long size = m.GetProperty("size").GetInt64();
            string sha256 = Text("sha256");
            string closure = Text("payload_closure_sha256");
            int helperProtocol = m.GetProperty("helper_protocol").GetInt32();
            string helperClosure = Text("helper_bundle_sha256");
            var requiredHelper = new BetaHelperIdentity(helperProtocol, helperClosure);
            if (!requiredHelper.IsValid || requiredHelper != EnrolledHelperIdentity)
                throw new CryptographicException("Signed beta requires a different or unsupported protected helper; manual bootstrap required.");
            if (Text("asset") != asset || Text("url") != url || size <= 0 || size > GitHubUpdate.MaxInstallerBytes ||
                expected.Installer.Name != asset || expected.Installer.Url.OriginalString != url || expected.Installer.Size != size ||
                !Regex.IsMatch(sha256, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant) ||
                !Regex.IsMatch(closure, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant))
                throw new InvalidDataException("Beta installer metadata does not match signed manifest.");
            return new(version, beta, tag, releaseId, serial, commit, issued, expires, new(asset, new Uri(url), size), sha256, closure, helperProtocol, helperClosure);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException)
        { throw new InvalidDataException("Invalid beta manifest.", ex); }
    }

    /// <summary>One-time manually installed bootstrap verification. This path is
    /// deliberately separate from newer-only update discovery and staging. It
    /// requires the exact compiled version and source commit from protected code,
    /// the independently verified immutable release identity and an exact retained
    /// installer stream. Authorization must be derived by the trusted bootstrap
    /// under its enrollment lock and reread after verification. A successful result
    /// is still not enrollment, a journal write, or an installation/launch permit.
    /// The caller must independently verify the installed payload closure before
    /// initializing protected journal state; do not invoke this for recovery of an
    /// existing/missing-corrupt journal or from the ordinary update path.</summary>
    public async Task<SignedBetaManifest> VerifyBootstrapAsync(ReadOnlyMemory<byte> manifestBytes,
        ReadOnlyMemory<byte> signatureBytes, BetaReleaseIdentity expected, string compiledVersion,
        string compiledSourceCommit, Func<BetaBootstrapEnrollmentAuthorization> readAuthorization,
        Stream exactRetainedInstaller, CancellationToken ct = default)
    {
        BetaBootstrapEnrollmentAuthorization RequireAuthorization()
        {
            var authorization = readAuthorization();
            if (!_canonicalCompiledPin || !authorization.ExplicitManualEnrollmentApproved || !authorization.ProtectedJournalAbsent ||
                !authorization.VerifiedProtectedBootstrapIdentity || !authorization.ImmutableGitHubReleaseVerified ||
                authorization.IndependentlyVerifiedPinSha256 != _compiledPinFingerprint ||
                authorization.IndependentlyVerifiedHelperIdentity != EnrolledHelperIdentity)
                throw new InvalidOperationException("Manual beta bootstrap enrollment is not authorized.");
            return authorization;
        }
        var initial = RequireAuthorization();
        if (compiledSourceCommit != expected.SourceCommit || !Regex.IsMatch(compiledSourceCommit, @"\A[0-9a-f]{40}\z", RegexOptions.CultureInvariant) ||
            compiledSourceCommit.All(c => c == '0'))
            throw new InvalidDataException("Bootstrap source does not match the exact compiled source commit.");
        if (!exactRetainedInstaller.CanRead || !exactRetainedInstaller.CanSeek || exactRetainedInstaller.Position != 0 ||
            manifestBytes.Length is < 1 or > MaxManifestBytes || signatureBytes.Length is < 1 or > MaxSignatureBytes)
            throw new InvalidDataException("Bootstrap requires a bounded signed identity and retained installer from the start.");
        byte[] manifest = manifestBytes.ToArray(), signature = signatureBytes.ToArray();
        // A zero floor is valid ONLY for explicitly authorized first enrollment.
        // Positive serial and exact compiled version are required by the core.
        var verified = VerifyCore(manifest, signature, expected, compiledVersion, 0, sameVersionBootstrap: true);
        if (verified.Installer.Size != exactRetainedInstaller.Length)
            throw new InvalidDataException("Bootstrap retained installer length differs from signed identity.");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromMinutes(10));
        var token = lifetime.Token;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long remaining = verified.Installer.Size;
        while (remaining > 0)
        {
            int read = await exactRetainedInstaller.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), token).ConfigureAwait(false);
            if (read <= 0) throw new InvalidDataException("Incomplete bootstrap retained installer.");
            hash.AppendData(buffer.AsSpan(0, read)); remaining -= read;
        }
        if (await exactRetainedInstaller.ReadAsync(buffer.AsMemory(0, 1), token).ConfigureAwait(false) != 0)
            throw new InvalidDataException("Bootstrap retained installer exceeds signed size.");
        if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(verified.Sha256), hash.GetHashAndReset()))
            throw new CryptographicException("Bootstrap retained installer differs from signed identity.");
        if (RequireAuthorization() != initial) throw new InvalidOperationException("Manual beta bootstrap authorization changed.");
        // Reconfirm signature, validity and exact compiled identity after hashing.
        var final = VerifyCore(manifest, signature, expected, compiledVersion, 0, sameVersionBootstrap: true);
        if (final != verified) throw new CryptographicException("Bootstrap manifest changed during verification.");
        token.ThrowIfCancellationRequested();
        exactRetainedInstaller.Position = 0;
        return final;
    }

    private static DateTimeOffset ParseUtc(string value)
    {
        if (!DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time))
            throw new InvalidDataException("Invalid UTC manifest timestamp.");
        return time;
    }

    /// <summary>Verify and download to a caller-owned new exclusive staging stream.
    /// A successful return authenticates bytes only; it is not an execution permit.
    /// Caller must discard the staging object on failure, and a protected helper
    /// must reverify signed bytes, serial, and installer using safe file handles.
    /// </summary>
    public async Task<SignedBetaManifest> VerifyAndStageAsync(ReadOnlyMemory<byte> manifestBytes,
        ReadOnlyMemory<byte> signatureBytes, BetaReleaseIdentity expected, string installedVersion, long installedSerialFloor,
        Stream exclusiveStaging, bool userOptedIn, CancellationToken ct = default)
    {
        if (!userOptedIn) throw new InvalidOperationException("Beta staging is not enabled.");
        if (!exclusiveStaging.CanRead || !exclusiveStaging.CanWrite || !exclusiveStaging.CanSeek ||
            exclusiveStaging.Position != 0 || exclusiveStaging.Length != 0)
            throw new InvalidOperationException("A fresh exclusive staging stream is required.");
        var verified = Verify(manifestBytes.Span, signatureBytes.Span, expected, installedVersion, installedSerialFloor);
        // ResponseHeadersRead limits HttpClient timeout to headers. Bound the
        // entire staging operation as well, including content and local hashing.
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromMinutes(10));
        var stagingToken = lifetime.Token;
        try
        {
            using var response = await OpenAssetAsync(verified.Installer.Url, stagingToken);
            if (response.Content.Headers.ContentLength is long length && length != verified.Installer.Size)
                throw new InvalidDataException("Unexpected beta installer length.");
            await using var source = await response.Content.ReadAsStreamAsync(stagingToken);
            var buffer = new byte[65536];
            long received = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, stagingToken)) != 0)
            {
                received += read;
                if (received > verified.Installer.Size) throw new InvalidDataException("Beta installer exceeds signed size.");
                await exclusiveStaging.WriteAsync(buffer.AsMemory(0, read), stagingToken);
            }
            if (received != verified.Installer.Size) throw new InvalidDataException("Incomplete beta installer.");
            await exclusiveStaging.FlushAsync(stagingToken);
            if (exclusiveStaging.Length != verified.Installer.Size) throw new InvalidDataException("Staged beta installer length mismatch.");
            exclusiveStaging.Position = 0;
            byte[] actual = await SHA256.HashDataAsync(exclusiveStaging, stagingToken);
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(verified.Sha256), actual))
                throw new CryptographicException("Beta installer hash mismatch.");
            if (verified.ExpiresUtc <= _clock.GetUtcNow()) throw new InvalidDataException("Beta manifest expired while staging.");
            exclusiveStaging.Position = 0;
            return verified;
        }
        catch
        {
            // Caller owns the stream/handle and must discard it even if cleanup fails.
            try { exclusiveStaging.SetLength(0); exclusiveStaging.Position = 0; } catch (IOException) { }
            throw;
        }
    }

    private async Task<HttpResponseMessage> OpenAssetAsync(Uri uri, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            try
            {
                if (response.RequestMessage?.RequestUri != uri) throw new InvalidDataException("Unexpected beta response origin.");
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    var redirect = response.Headers.Location;
                    if (redirect is null || !redirect.IsAbsoluteUri || redirect.Scheme != "https" ||
                        !redirect.IsDefaultPort || redirect.UserInfo.Length != 0 || redirect.Fragment.Length != 0 ||
                        redirect.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                        throw new InvalidDataException("Unexpected beta release redirect.");
                    uri = redirect;
                    response.Dispose();
                    continue;
                }
                response.EnsureSuccessStatusCode();
                return response;
            }
            catch { response.Dispose(); throw; }
        }
        throw new InvalidDataException("Too many beta asset redirects.");
    }

    public void Dispose() { _http.Dispose(); _key.Dispose(); }
}
