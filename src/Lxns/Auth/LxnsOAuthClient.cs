using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lemonkuma.Prober.Lxns.Auth;

/// <summary>
/// Lxns's OAuth/OIDC endpoints. Root address hard-coded; everything else comes from discovery and
/// the issuer is checked. Confidential client with PKCE on top.
/// </summary>
public sealed class LxnsOAuthClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly LxnsOAuthOptions _options;
    private readonly TimeProvider _time;

    private LxnsOAuthMetadata? _metadata;
    private DateTimeOffset _metadataExpiresAt;
    private string? _jwks;
    private DateTimeOffset _jwksExpiresAt;
    private readonly SemaphoreSlim _metadataLock = new(1, 1);

    public LxnsOAuthClient(LxnsOAuthOptions options, HttpMessageHandler? handler = null,
        TimeProvider? timeProvider = null)
    {
        _options = options;
        _time = timeProvider ?? TimeProvider.System;
        _http = new(handler ?? new HttpClientHandler(), false) { BaseAddress = options.BaseAddress };
    }

    public async Task<LxnsOAuthMetadata> GetMetadataAsync(CancellationToken cancellationToken = default)
    {
        if (IsFresh(_metadataExpiresAt) && _metadata is not null)
        {
            return _metadata;
        }

        await _metadataLock.WaitAsync(cancellationToken);
        try
        {
            if (IsFresh(_metadataExpiresAt) && _metadata is not null)
            {
                return _metadata;
            }

            using HttpResponseMessage response =
                await _http.GetAsync(".well-known/openid-configuration", cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            LxnsOAuthMetadata metadata =
                await response.Content.ReadFromJsonAsync<LxnsOAuthMetadata>(cancellationToken) ??
                throw new InvalidOperationException("Empty discovery document");

            string expectedIssuer = _options.BaseAddress.GetLeftPart(UriPartial.Authority);
            if (!string.Equals(metadata.Issuer.TrimEnd('/'), expectedIssuer, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Discovery document issuer '{metadata.Issuer}' does not match '{expectedIssuer}'.");
            }

            _metadata = metadata;
            _metadataExpiresAt = _time.GetUtcNow() + _options.DiscoveryCacheLifetime;
            return metadata;
        }
        finally
        {
            _metadataLock.Release();
        }
    }

    public async Task<string> GetJwksJsonAsync(CancellationToken cancellationToken = default)
    {
        if (IsFresh(_jwksExpiresAt) && _jwks is not null)
        {
            return _jwks;
        }

        LxnsOAuthMetadata metadata = await GetMetadataAsync(cancellationToken);
        using HttpResponseMessage response = await _http.GetAsync(metadata.JwksUri, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        _jwks = await response.Content.ReadAsStringAsync(cancellationToken);
        _jwksExpiresAt = _time.GetUtcNow() + _options.JwksCacheLifetime;
        return _jwks;
    }

    public string BuildAuthorizationUrl(string state, string codeChallenge, string nonce)
    {
        LxnsOAuthMetadata metadata = _metadata ??
            throw new InvalidOperationException("Discovery must run before building the authorization URL.");

        Dictionary<string, string> query = new()
        {
            ["response_type"] = "code",
            ["client_id"] = _options.ClientId,
            ["redirect_uri"] = _options.RedirectUri.ToString(),
            ["scope"] = _options.Scope,
            ["state"] = state,
            ["nonce"] = nonce,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
        };
        string joined = string.Join("&", query.Select(pair =>
            $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));
        return metadata.AuthorizationEndpoint + "?" + joined;
    }

    public async Task<LxnsTokenResponse> ExchangeCodeAsync(string code, string codeVerifier,
        CancellationToken cancellationToken = default)
    {
        LxnsOAuthMetadata metadata = await GetMetadataAsync(cancellationToken);
        using HttpResponseMessage response = await PostJsonAsync(metadata.TokenEndpoint, new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = _options.RedirectUri.ToString(),
            ["client_id"] = _options.ClientId,
            ["client_secret"] = _options.ClientSecret,
            ["code_verifier"] = codeVerifier,
        }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await ReadTokenAsync(response, cancellationToken);
    }

    public async Task<LxnsTokenResponse> RefreshAsync(string refreshToken,
        CancellationToken cancellationToken = default)
    {
        LxnsOAuthMetadata metadata = await GetMetadataAsync(cancellationToken);
        using HttpResponseMessage response = await PostJsonAsync(metadata.TokenEndpoint, new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = _options.ClientId,
            ["client_secret"] = _options.ClientSecret,
        }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await ReadTokenAsync(response, cancellationToken);
    }

    public async Task<LxnsUserInfo> GetUserInfoAsync(string accessToken,
        CancellationToken cancellationToken = default)
    {
        LxnsOAuthMetadata metadata = await GetMetadataAsync(cancellationToken);
        using HttpRequestMessage request = new(HttpMethod.Get, metadata.UserInfoEndpoint);
        request.Headers.Authorization = new("Bearer", accessToken);
        using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<LxnsUserInfo>(cancellationToken) ??
               throw new InvalidOperationException("Empty userinfo response");
    }

    /// <summary>Cheap authenticated call used to tell whether the player switched third-party access off.</summary>
    public async Task<(HttpStatusCode Status, string? Message)> ProbePlayerAsync(string accessToken,
        CancellationToken cancellationToken = default)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/v0/user/maimai/player");
        request.Headers.Authorization = new("Bearer", accessToken);
        using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        string? message = null;
        try
        {
            message = JsonSerializer.Deserialize<LxnsEnvelope>(body)?.Message;
        }
        catch (JsonException)
        {
        }

        return (response.StatusCode, message);
    }

    private Task<HttpResponseMessage> PostJsonAsync(string endpoint, Dictionary<string, string> body,
        CancellationToken cancellationToken) =>
        _http.PostAsJsonAsync(endpoint, body, cancellationToken);

    private static async Task<LxnsTokenResponse> ReadTokenAsync(HttpResponseMessage response,
        CancellationToken cancellationToken) =>
        await response.Content.ReadFromJsonAsync<LxnsTokenResponse>(cancellationToken) ??
        throw new InvalidOperationException("Empty token response");

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        LxnsErrorResponse? error = null;
        try
        {
            error = await response.Content.ReadFromJsonAsync<LxnsErrorResponse>(cancellationToken);
        }
        catch (JsonException)
        {
        }

        throw LxnsOAuthException.From(error?.Error ?? "unknown_error", error?.ErrorDescription,
            response.StatusCode);
    }

    private bool IsFresh(DateTimeOffset expiresAt) => _time.GetUtcNow() < expiresAt;

    public void Dispose() => _http.Dispose();

    private sealed record LxnsErrorResponse
    {
        [JsonPropertyName("error")]
        public string? Error { get; init; }

        [JsonPropertyName("error_description")]
        public string? ErrorDescription { get; init; }
    }

    private sealed record LxnsEnvelope
    {
        [JsonPropertyName("message")]
        public string? Message { get; init; }
    }
}

public sealed record LxnsOAuthMetadata
{
    [JsonPropertyName("issuer")]
    public string Issuer { get; init; } = "";

    [JsonPropertyName("authorization_endpoint")]
    public string AuthorizationEndpoint { get; init; } = "";

    [JsonPropertyName("token_endpoint")]
    public string TokenEndpoint { get; init; } = "";

    [JsonPropertyName("userinfo_endpoint")]
    public string UserInfoEndpoint { get; init; } = "";

    [JsonPropertyName("jwks_uri")]
    public string JwksUri { get; init; } = "";
}

public sealed record LxnsTokenResponse
{
    [JsonPropertyName("access_token")]
    public string AccessToken { get; init; } = "";

    [JsonPropertyName("expires_in")]
    public int ExpiresIn { get; init; }

    [JsonPropertyName("refresh_token")]
    public string? RefreshToken { get; init; }

    [JsonPropertyName("scope")]
    public string? Scope { get; init; }

    [JsonPropertyName("id_token")]
    public string? IdToken { get; init; }
}

public sealed record LxnsUserInfo
{
    [JsonPropertyName("sub")]
    public string Sub { get; init; } = "";

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("preferred_username")]
    public string? PreferredUsername { get; init; }
}
