using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lemonkuma.Prober.DivingFish.Auth;

/// <summary>
/// The authorization server at auth.diving-fish.com. Only the root address is hard-coded; every
/// endpoint comes from the discovery document. Confidential client only.
/// </summary>
public sealed class DfOAuthClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly DfOAuthOptions _options;
    private readonly TimeProvider _time;

    private DfOAuthMetadata? _metadata;
    private DateTimeOffset _metadataExpiresAt;
    private string? _jwks;
    private DateTimeOffset _jwksExpiresAt;
    private readonly SemaphoreSlim _metadataLock = new(1, 1);

    public DfOAuthClient(DfOAuthOptions options, HttpMessageHandler? handler = null, TimeProvider? timeProvider = null)
    {
        _options = options;
        _time = timeProvider ?? TimeProvider.System;
        _http = new(handler ?? new HttpClientHandler(), false) { BaseAddress = options.BaseAddress };
    }

    public async Task<DfOAuthMetadata> GetMetadataAsync(CancellationToken cancellationToken = default)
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
            DfOAuthMetadata metadata =
                await response.Content.ReadFromJsonAsync<DfOAuthMetadata>(cancellationToken) ??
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

        DfOAuthMetadata metadata = await GetMetadataAsync(cancellationToken);
        using HttpResponseMessage response = await _http.GetAsync(metadata.JwksUri, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        _jwks = await response.Content.ReadAsStringAsync(cancellationToken);
        _jwksExpiresAt = _time.GetUtcNow() + _options.JwksCacheLifetime;
        return _jwks;
    }

    public async Task<DfDeviceAuthorization> StartDeviceAuthorizationAsync(string subjectRef, string bindingLabel,
        CancellationToken cancellationToken = default)
    {
        DfOAuthMetadata metadata = await GetMetadataAsync(cancellationToken);
        using HttpResponseMessage response = await PostFormAsync(metadata.DeviceAuthorizationEndpoint, new()
        {
            ["client_id"] = _options.ClientId,
            ["client_secret"] = _options.ClientSecret,
            ["scope"] = _options.Scope,
            ["subject_ref"] = subjectRef,
            ["binding_label"] = bindingLabel,
        }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<DfDeviceAuthorization>(cancellationToken) ??
               throw new InvalidOperationException("Empty device authorization response");
    }

    /// <summary>Throws <see cref="DfOAuthError.AuthorizationPending"/> while the user has not acted.</summary>
    public async Task<DfTokenResponse> PollDeviceTokenAsync(string deviceCode,
        CancellationToken cancellationToken = default)
    {
        DfOAuthMetadata metadata = await GetMetadataAsync(cancellationToken);
        using HttpResponseMessage response = await PostFormAsync(metadata.TokenEndpoint, new()
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            ["device_code"] = deviceCode,
            ["client_id"] = _options.ClientId,
            ["client_secret"] = _options.ClientSecret,
        }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await ReadTokenAsync(response, cancellationToken);
    }

    public async Task<DfTokenResponse> ExchangeOnBehalfOfAsync(string subject, string? scope = null,
        CancellationToken cancellationToken = default)
    {
        DfOAuthMetadata metadata = await GetMetadataAsync(cancellationToken);
        using HttpResponseMessage response = await PostFormAsync(metadata.TokenEndpoint, new()
        {
            ["grant_type"] = "urn:diving-fish:params:oauth:grant-type:on-behalf-of",
            ["client_id"] = _options.ClientId,
            ["client_secret"] = _options.ClientSecret,
            ["subject"] = subject,
            ["scope"] = scope ?? _options.Scope,
        }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await ReadTokenAsync(response, cancellationToken);
    }

    public async Task<DfTokenResponse> RefreshAsync(string refreshToken,
        CancellationToken cancellationToken = default)
    {
        DfOAuthMetadata metadata = await GetMetadataAsync(cancellationToken);
        using HttpResponseMessage response = await PostFormAsync(metadata.TokenEndpoint, new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = _options.ClientId,
            ["client_secret"] = _options.ClientSecret,
        }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await ReadTokenAsync(response, cancellationToken);
    }

    public async Task RevokeAsync(string token, string? tokenTypeHint = null,
        CancellationToken cancellationToken = default)
    {
        DfOAuthMetadata metadata = await GetMetadataAsync(cancellationToken);
        if (metadata.RevocationEndpoint is null)
        {
            return;
        }

        Dictionary<string, string> form = new()
        {
            ["token"] = token,
            ["client_id"] = _options.ClientId,
            ["client_secret"] = _options.ClientSecret,
        };
        if (tokenTypeHint is not null)
        {
            form["token_type_hint"] = tokenTypeHint;
        }

        using HttpResponseMessage response = await PostFormAsync(metadata.RevocationEndpoint, form, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private Task<HttpResponseMessage> PostFormAsync(string endpoint, Dictionary<string, string> form,
        CancellationToken cancellationToken) =>
        _http.PostAsync(endpoint, new FormUrlEncodedContent(form), cancellationToken);

    private static async Task<DfTokenResponse> ReadTokenAsync(HttpResponseMessage response,
        CancellationToken cancellationToken) =>
        await response.Content.ReadFromJsonAsync<DfTokenResponse>(cancellationToken) ??
        throw new InvalidOperationException("Empty token response");

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        DfErrorResponse? error = null;
        try
        {
            error = await response.Content.ReadFromJsonAsync<DfErrorResponse>(cancellationToken);
        }
        catch (JsonException)
        {
        }

        throw DfOAuthException.From(error?.Error ?? "unknown_error", error?.ErrorDescription, response.StatusCode);
    }

    private bool IsFresh(DateTimeOffset expiresAt) => _time.GetUtcNow() < expiresAt;

    public void Dispose() => _http.Dispose();

    private sealed record DfErrorResponse
    {
        [JsonPropertyName("error")]
        public string? Error { get; init; }

        [JsonPropertyName("error_description")]
        public string? ErrorDescription { get; init; }
    }
}

public sealed record DfOAuthMetadata
{
    [JsonPropertyName("issuer")]
    public string Issuer { get; init; } = "";

    [JsonPropertyName("token_endpoint")]
    public string TokenEndpoint { get; init; } = "";

    [JsonPropertyName("device_authorization_endpoint")]
    public string DeviceAuthorizationEndpoint { get; init; } = "";

    [JsonPropertyName("revocation_endpoint")]
    public string? RevocationEndpoint { get; init; }

    [JsonPropertyName("jwks_uri")]
    public string JwksUri { get; init; } = "";
}

public sealed record DfDeviceAuthorization
{
    [JsonPropertyName("device_code")]
    public string DeviceCode { get; init; } = "";

    [JsonPropertyName("user_code")]
    public string UserCode { get; init; } = "";

    [JsonPropertyName("verification_uri")]
    public string VerificationUri { get; init; } = "";

    [JsonPropertyName("verification_uri_complete")]
    public string? VerificationUriComplete { get; init; }

    [JsonPropertyName("expires_in")]
    public int ExpiresIn { get; init; }

    [JsonPropertyName("interval")]
    public int Interval { get; init; } = 5;
}

public sealed record DfTokenResponse
{
    [JsonPropertyName("access_token")]
    public string AccessToken { get; init; } = "";

    [JsonPropertyName("expires_in")]
    public int ExpiresIn { get; init; }

    [JsonPropertyName("refresh_token")]
    public string? RefreshToken { get; init; }

    [JsonPropertyName("scope")]
    public string? Scope { get; init; }

    [JsonPropertyName("sub")]
    public string? Subject { get; init; }
}
