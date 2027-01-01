// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Psn;

/// <summary>One outbound HTTP request, mirroring pcpsparty/psn.py's PsnRequest dataclass.</summary>
public sealed record PsnHttpRequest(
    string Method,
    string Url,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    byte[]? Body = null)
{
    /// <summary>
    /// Overrides the record-generated <c>ToString()</c>, which would otherwise
    /// print the full <see cref="Url"/> (PSN OAuth calls carry tokens and
    /// codes in the query string, and <c>PsnOAuthClient.FetchUserIdAsync</c>
    /// embeds the access token directly in the URL *path*), every
    /// <see cref="Headers"/> value (including Authorization) and the raw
    /// <see cref="Body"/> bytes. Only scheme and host survive; the path is
    /// never included, since it can itself carry a secret. Never log or
    /// display the original value.
    /// </summary>
    public override string ToString()
    {
        string redactedUrl = Uri.TryCreate(Url, UriKind.Absolute, out Uri? uri)
            ? $"{uri.Scheme}://{uri.Host}"
            : "<redacted>";
        string body = Body is null ? "null" : $"<redacted:{Body.Length} bytes>";
        return $"PsnHttpRequest {{ Method = {Method}, Url = {redactedUrl}, "
            + $"Headers = <redacted:{Headers.Count} header(s)>, Body = {body} }}";
    }
}

/// <summary>One HTTP response, mirroring pcpsparty/psn.py's PsnResponse dataclass.</summary>
public sealed record PsnHttpResponse(int Status, string ContentType, byte[] Body);

/// <summary>
/// Transport seam for <see cref="PsnOAuthClient"/>: production code supplies
/// an <see cref="System.Net.Http.HttpClient"/>-backed implementation (in
/// SquadDock.Windows), while SquadDock.Core.Tests uses fakes so every OAuth
/// code path — success, HTTP errors, malformed JSON, rate limiting — is
/// exercised with zero network access and zero real PSN traffic.
/// </summary>
public interface IPsnHttpTransport
{
    Task<PsnHttpResponse> SendAsync(PsnHttpRequest request, CancellationToken cancellationToken = default);
}
