// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SquadDock.Core.Psn;

/// <summary>
/// chiaki-ng's public Remote Play OAuth client identity and endpoints,
/// ported verbatim from pcpsparty/psn.py (itself ported from chiaki-ng's
/// QmlBackend::psnLoginUrl / initPsnAuth, AGPL-3.0). These are not SquadDock
/// secrets: they already ship in chiaki-ng and in this repository's Python
/// client. Using them from a non-Sony client is not a sanctioned
/// integration and may violate Sony's terms; keep this behind the research
/// label and docs/psn-login-plan.md's release gate for any shipped build.
///
/// The scopes below are Remote Play scopes only: they grant no PS Party
/// access. Party membership/voice goes through the native squadbridge
/// research bridge (see SquadBridge/), not this OAuth flow.
/// </summary>
public static class PsnAuthConfig
{
    public const string ClientId = "ba495a24-818c-472b-b12d-ff231c1b5745";
    public const string ClientSecret = "mvaiZkRsAsI1IBkY";
    public const string AuthorityHost = "auth.api.sonyentertainmentnetwork.com";
    public const string TokenUrl = "https://auth.api.sonyentertainmentnetwork.com/2.0/oauth/token";
    public const string AuthorizeUrl = "https://auth.api.sonyentertainmentnetwork.com/2.0/oauth/authorize";

    /// <summary>
    /// The redirect page the user's browser lands on after sign-in; this
    /// client registration has no app-controlled loopback redirect, so the
    /// user copies that URL and pastes it back (see PsnOAuthClient.ExtractRedirectCode).
    /// </summary>
    public const string RedirectPage = "https://remoteplay.dl.playstation.net/remoteplay/redirect";

    /// <summary>chiaki-ng hole-punch device UID prefix (libchiaki remote/holepunch.c).</summary>
    public const string DuidPrefix = "0000000700410080";

    /// <summary>chiaki-ng's Remote Play scope list, verbatim.</summary>
    public static readonly IReadOnlyList<string> Scopes = new[]
    {
        "psn:clientapp",
        "referenceDataService:countryConfig.read",
        "pushNotification:webSocket.desktop.connect",
        "sessionManager:remotePlaySession.system.update",
    };

    public static string ScopeString => string.Join(" ", Scopes);
}
