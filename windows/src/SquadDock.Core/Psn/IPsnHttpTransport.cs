// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Psn;

/// <summary>One outbound HTTP request, mirroring pcpsparty/psn.py's PsnRequest dataclass.</summary>
public sealed record PsnHttpRequest(
    string Method,
    string Url,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    byte[]? Body = null);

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
