// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SquadDock.Core.Psn;

/// <summary>Generic, sanitized sign-in failure; never carries codes, tokens or URLs.</summary>
public sealed class PsnLoginException : Exception
{
    public PsnLoginException(string message) : base(message)
    {
    }
}

/// <summary>
/// PSN sign-in mirroring chiaki-ng's Remote Play OAuth flow (research only),
/// ported from pcpsparty/psn.py's PsnLogin. Authorization-code paste-back
/// flow: build the authorize URL, open it in the system browser, the user
/// signs in and pastes back the resulting redirect URL, which is exchanged
/// for tokens. No PKCE and no state parameter, matching chiaki-ng.
///
/// Token material is only ever held by the caller (as a <see cref="PsnTokens"/>
/// value) — this class is stateless between calls so it is trivially safe to
/// share and to unit test with a fake <see cref="IPsnHttpTransport"/>.
/// </summary>
public sealed class PsnOAuthClient
{
    private static readonly Regex ErrorCodePattern = new("^[a-z0-9_]{1,64}$", RegexOptions.Compiled);

    private readonly IPsnHttpTransport _transport;
    private readonly Func<DateTimeOffset> _clock;

    public PsnOAuthClient(IPsnHttpTransport transport, Func<DateTimeOffset>? clock = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>chiaki-ng's psnLoginUrl(): authorize URL plus a random hole-punch duid.</summary>
    public string BuildAuthorizeUrl()
    {
        string duid = PsnAuthConfig.DuidPrefix + RandomHex(16);
        var query = new List<KeyValuePair<string, string>>
        {
            new("service_entity", "urn:service-entity:psn"),
            new("response_type", "code"),
            new("client_id", PsnAuthConfig.ClientId),
            new("redirect_uri", PsnAuthConfig.RedirectPage),
            new("scope", PsnAuthConfig.ScopeString),
            new("request_locale", "en_US"),
            new("ui", "pr"),
            new("service_logo", "ps"),
            new("layout_type", "popup"),
            new("smcid", "remoteplay"),
            new("prompt", "always"),
            new("PlatformPrivacyWs1", "minimal"),
            new("duid", duid),
        };
        return $"{PsnAuthConfig.AuthorizeUrl}?{EncodeForm(query)}";
    }

    /// <summary>
    /// chiaki-ng's initPsnAuth: pulls "code" out of the pasted redirect URL.
    /// Error messages stay generic and never echo the URL or the code.
    /// </summary>
    public static string ExtractRedirectCode(string? pastedUrl)
    {
        if (string.IsNullOrEmpty(pastedUrl) || pastedUrl.Length > 4096)
        {
            throw new PsnLoginException("Paste the full redirect URL from your browser's address bar.");
        }
        if (!pastedUrl.StartsWith(PsnAuthConfig.RedirectPage, StringComparison.Ordinal))
        {
            throw new PsnLoginException("That URL is not the PlayStation redirect page " +
                                         "(remoteplay.dl.playstation.net/remoteplay/redirect).");
        }

        if (!Uri.TryCreate(pastedUrl, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != "https"
            || !string.Equals(uri.Host, "remoteplay.dl.playstation.net", StringComparison.Ordinal)
            || uri.AbsolutePath != "/remoteplay/redirect"
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new PsnLoginException("Invalid redirect URL.");
        }

        Dictionary<string, string> fields = ParseQuery(uri.Query);
        if (!fields.TryGetValue("code", out string? code)
            || code.Length is < 1 or > 2048
            || !IsPrintableAscii(code))
        {
            throw new PsnLoginException("The redirect URL carries no authorization code.");
        }
        return code;
    }

    /// <summary>chiaki-ng's initPsnAuth: code exchange, then account ID fetch.</summary>
    public async Task<PsnTokens> ExchangeAuthorizationCodeAsync(string pastedUrl,
        CancellationToken cancellationToken = default)
    {
        string code = ExtractRedirectCode(pastedUrl);
        var form = new List<KeyValuePair<string, string>>
        {
            new("grant_type", "authorization_code"),
            new("code", code),
            new("scope", PsnAuthConfig.ScopeString),
            new("redirect_uri", PsnAuthConfig.RedirectPage),
        };
        (string access, string? refresh, long expiresAt) =
            await ExchangeAsync(form, cancellationToken).ConfigureAwait(false);
        string userId = await FetchUserIdAsync(access, cancellationToken).ConfigureAwait(false);
        string accountId = PsnAccountId.FromUserId(userId);
        return new PsnTokens(access, refresh, expiresAt, accountId);
    }

    /// <summary>chiaki-ng's PSNToken::RefreshPsnToken.</summary>
    public async Task<PsnTokens> RefreshAsync(PsnTokens current, CancellationToken cancellationToken = default)
    {
        if (current is null || string.IsNullOrEmpty(current.RefreshToken))
        {
            throw new PsnLoginException("No refresh token stored; sign in again.");
        }
        var form = new List<KeyValuePair<string, string>>
        {
            new("grant_type", "refresh_token"),
            new("refresh_token", current.RefreshToken),
            new("scope", PsnAuthConfig.ScopeString),
            new("redirect_uri", PsnAuthConfig.RedirectPage),
        };
        (string access, string? refresh, long expiresAt) =
            await ExchangeAsync(form, cancellationToken).ConfigureAwait(false);
        return current with
        {
            AccessToken = access,
            RefreshToken = refresh ?? current.RefreshToken,
            ExpiresAtUnixSeconds = expiresAt,
        };
    }

    private async Task<(string Access, string? Refresh, long ExpiresAt)> ExchangeAsync(
        IReadOnlyList<KeyValuePair<string, string>> form, CancellationToken cancellationToken)
    {
        CheckEndpoint(PsnAuthConfig.TokenUrl);
        byte[] body = Encoding.ASCII.GetBytes(EncodeForm(form));
        var request = new PsnHttpRequest("POST", PsnAuthConfig.TokenUrl, new[]
        {
            new KeyValuePair<string, string>("Authorization", BasicAuthHeader()),
            new KeyValuePair<string, string>("Content-Type", "application/x-www-form-urlencoded"),
            new KeyValuePair<string, string>("Accept", "application/json"),
        }, body);
        PsnHttpResponse response = await _transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
        Dictionary<string, JsonElement> data = ParseJsonObject(response, "token");

        if (data.TryGetValue("error", out JsonElement errorElement) && errorElement.ValueKind == JsonValueKind.String)
        {
            throw new PsnLoginException($"Sony sign-in failed: {SafeError(errorElement.GetString())}.");
        }
        if (!data.TryGetValue("access_token", out JsonElement accessElement)
            || accessElement.ValueKind != JsonValueKind.String)
        {
            throw new PsnLoginException("Sony sign-in failed: invalid token response.");
        }
        string access = accessElement.GetString() ?? string.Empty;
        if (access.Length is < 1 or > 8192 || !IsPrintableAscii(access))
        {
            throw new PsnLoginException("Sony sign-in failed: invalid token response.");
        }
        if (!data.TryGetValue("expires_in", out JsonElement expiresElement)
            || expiresElement.ValueKind != JsonValueKind.Number
            || !expiresElement.TryGetInt64(out long expiresIn)
            || expiresIn is < 1 or > 86400)
        {
            throw new PsnLoginException("Sony sign-in failed: invalid token response.");
        }
        string? refresh = null;
        if (data.TryGetValue("refresh_token", out JsonElement refreshElement)
            && refreshElement.ValueKind != JsonValueKind.Null)
        {
            if (refreshElement.ValueKind != JsonValueKind.String
                || refreshElement.GetString() is not { Length: >= 1 and <= 8192 } refreshValue)
            {
                throw new PsnLoginException("Sony sign-in failed: invalid token response.");
            }
            refresh = refreshValue;
        }
        long expiresAt = _clock().ToUnixTimeSeconds() + expiresIn;
        return (access, refresh, expiresAt);
    }

    private async Task<string> FetchUserIdAsync(string accessToken, CancellationToken cancellationToken)
    {
        // chiaki-ng queries the token endpoint path with the access token.
        string url = $"{PsnAuthConfig.TokenUrl}/{Uri.EscapeDataString(accessToken)}";
        CheckEndpoint(url);
        var request = new PsnHttpRequest("GET", url, new[]
        {
            new KeyValuePair<string, string>("Authorization", BasicAuthHeader()),
            new KeyValuePair<string, string>("Accept", "application/json"),
        });
        PsnHttpResponse response = await _transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
        Dictionary<string, JsonElement> data = ParseJsonObject(response, "account");
        if (!data.TryGetValue("user_id", out JsonElement userIdElement)
            || userIdElement.ValueKind != JsonValueKind.String
            || userIdElement.GetString() is not { } userId
            || !PsnAccountId.IsValidUserIdFormat(userId))
        {
            throw new PsnLoginException("Sony sign-in failed: invalid account response.");
        }
        return userId;
    }

    /// <summary>Refuses anything that is not the single Sony auth authority over HTTPS.</summary>
    private static void CheckEndpoint(string url)
    {
        bool ok = Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                  && uri.Scheme == "https"
                  && string.Equals(uri.Host, PsnAuthConfig.AuthorityHost, StringComparison.Ordinal)
                  && (uri.IsDefaultPort || uri.Port == 443)
                  && string.IsNullOrEmpty(uri.UserInfo)
                  && string.IsNullOrEmpty(uri.Fragment);
        if (!ok)
        {
            throw new PsnLoginException("Refusing a non-Sony auth endpoint.");
        }
    }

    private static Dictionary<string, JsonElement> ParseJsonObject(PsnHttpResponse response, string stage)
    {
        if (response is null || response.Body is null || response.Body.Length > 65536)
        {
            throw new PsnLoginException($"Sony {stage} response was invalid.");
        }
        if (response.Status != 200)
        {
            throw new PsnLoginException($"Sony {stage} request failed (HTTP {response.Status}).");
        }
        string contentType = (response.ContentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        if (contentType != "application/json")
        {
            throw new PsnLoginException($"Sony {stage} response was invalid.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(response.Body);
        }
        catch (JsonException)
        {
            throw new PsnLoginException($"Sony {stage} response was invalid.");
        }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new PsnLoginException($"Sony {stage} response was invalid.");
            }
            var result = new Dictionary<string, JsonElement>();
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (!result.TryAdd(property.Name, property.Value.Clone()))
                {
                    // Mirrors pcpsparty/psn.py's _unique_pairs: duplicate JSON members are refused.
                    throw new PsnLoginException($"Sony {stage} response was invalid.");
                }
            }
            return result;
        }
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var fields = new Dictionary<string, string>();
        string trimmed = query.Length > 0 && query[0] == '?' ? query[1..] : query;
        if (trimmed.Length == 0)
        {
            return fields;
        }
        foreach (string pair in trimmed.Split('&'))
        {
            if (pair.Length == 0)
            {
                throw new PsnLoginException("Invalid redirect URL.");
            }
            int eq = pair.IndexOf('=');
            string rawKey = eq >= 0 ? pair[..eq] : pair;
            string rawValue = eq >= 0 ? pair[(eq + 1)..] : string.Empty;
            string key, value;
            try
            {
                key = Uri.UnescapeDataString(rawKey.Replace('+', ' '));
                value = Uri.UnescapeDataString(rawValue.Replace('+', ' '));
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                throw new PsnLoginException("Invalid redirect URL.");
            }
            if (!fields.TryAdd(key, value))
            {
                throw new PsnLoginException("Invalid redirect URL.");
            }
        }
        return fields;
    }

    private static bool IsPrintableAscii(string value)
    {
        foreach (char c in value)
        {
            if (c is < (char)33 or > (char)126)
            {
                return false;
            }
        }
        return true;
    }

    private static string BasicAuthHeader()
    {
        byte[] combined = Encoding.UTF8.GetBytes($"{PsnAuthConfig.ClientId}:{PsnAuthConfig.ClientSecret}");
        return "Basic " + Convert.ToBase64String(combined);
    }

    private static string SafeError(string? error) =>
        error is not null && ErrorCodePattern.IsMatch(error) ? error : "unspecified error";

    private static string EncodeForm(IReadOnlyList<KeyValuePair<string, string>> pairs) =>
        string.Join("&", pairs.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));

    private static string RandomHex(int byteCount)
    {
        byte[] buffer = new byte[byteCount];
        System.Security.Cryptography.RandomNumberGenerator.Fill(buffer);
        return Convert.ToHexString(buffer).ToLowerInvariant();
    }
}
