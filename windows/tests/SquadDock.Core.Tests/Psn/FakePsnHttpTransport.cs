// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using SquadDock.Core.Psn;

namespace SquadDock.Core.Tests.Psn;

/// <summary>
/// Records every request and answers with a configurable response, so
/// PsnOAuthClient's HTTP-facing logic (endpoint checks, JSON validation,
/// error handling) is fully testable with zero network access.
/// </summary>
internal sealed class FakePsnHttpTransport : IPsnHttpTransport
{
    public List<PsnHttpRequest> Requests { get; } = new();

    public Func<PsnHttpRequest, PsnHttpResponse> Handler { get; set; } =
        _ => throw new InvalidOperationException("FakePsnHttpTransport.Handler was not configured.");

    public Task<PsnHttpResponse> SendAsync(PsnHttpRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        return Task.FromResult(Handler(request));
    }

    public static PsnHttpResponse Json(string json, int status = 200) =>
        new(status, "application/json", Encoding.UTF8.GetBytes(json));
}
