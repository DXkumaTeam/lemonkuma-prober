using Lemonkuma.Prober.Authorization;
using Lemonkuma.Utils;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lemonkuma.Prober.Lxns;

public abstract class LxnsClient
{
    private static readonly HttpClientHandler SharedHandler = new();

    private static readonly JsonSerializerOptions SharedJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new FractionJsonConverter() }
    };

    private static readonly string? UserAgentVersion = typeof(LxnsClient).Assembly.GetName().Version?.ToString();

    protected HttpClient _httpClient;
    protected JsonSerializerOptions _jsonOptions;

    protected LxnsClient(UpstreamTransport transport = default)
    {
        _httpClient = new(transport.Handler ?? SharedHandler, false)
        {
            BaseAddress = new("https://maimai.lxns.net/")
        };
        if (transport.Timeout is { } limit)
        {
            _httpClient.Timeout = limit;
        }

        _httpClient.DefaultRequestHeaders.UserAgent.Add(new("pjkuma-lemonkuma", UserAgentVersion));
        _jsonOptions = SharedJsonOptions;
    }

    protected async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await _httpClient.GetAsync(path, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<T>(_jsonOptions, cancellationToken) ??
               throw new InvalidOperationException("Failed to deserialize response");
    }

    protected async Task<HttpResponseMessage> PostAsync<T>(string path, T value,
        CancellationToken cancellationToken = default)
    {
        HttpResponseMessage response = await _httpClient.PostAsJsonAsync(path, value, _jsonOptions, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return response;
    }

    // Distinct from PostAsync<T>: some endpoints (e.g. the HTML upload) document a raw text
    // body, not a JSON-encoded string — PostAsJsonAsync would quote/escape it and send
    // application/json, which the backend won't parse as HTML.
    protected async Task<HttpResponseMessage> PostAsync(string path, string content, string mediaType,
        CancellationToken cancellationToken = default)
    {
        using StringContent requestContent = new(content, Encoding.UTF8, mediaType);
        HttpResponseMessage response = await _httpClient.PostAsync(path, requestContent, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return response;
    }

    // Public (unauthenticated) endpoints return the raw resource shape on success and only wrap
    // errors as {success,code,message}; the developer/personal API wraps both — either way, a
    // failure always carries a "message" we can pull out without knowing the success shape.
    protected async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string? message = null;
        try
        {
            ErrorResponse? error =
                await response.Content.ReadFromJsonAsync<ErrorResponse>(_jsonOptions, cancellationToken);
            message = error?.Message;
        }
        catch (JsonException)
        {
        }

        throw new LxnsApiException(
            ClassifyError(response.StatusCode, message),
            message ?? $"Request failed with status code {(int)response.StatusCode}.",
            response.StatusCode);
    }

    private static LxnsApiError ClassifyError(HttpStatusCode statusCode, string? message) =>
        statusCode switch
        {
            HttpStatusCode.Unauthorized => LxnsApiError.Unauthorized,
            HttpStatusCode.TooManyRequests => LxnsApiError.RateLimited,
            HttpStatusCode.Forbidden
                when message?.Contains("is disabled", StringComparison.OrdinalIgnoreCase) == true =>
                LxnsApiError.PermissionDisabled,
            HttpStatusCode.Forbidden => LxnsApiError.Forbidden,
            _ => LxnsApiError.Other,
        };

    private record ErrorResponse
    {
        [JsonPropertyName("message")]
        public string? Message { get; set; }
    }
}
