using Lemonkuma.Prober.DivingFish.Enums;
using Lemonkuma.Utils;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lemonkuma.Prober.DivingFish;

public abstract class DfClient
{
    private static readonly HttpClientHandler SharedHandler = new()
    {
        CheckCertificateRevocationList = false
    };

    private static readonly JsonSerializerOptions SharedJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new FractionJsonConverter() }
    };

    private static readonly string? UserAgentVersion = typeof(DfClient).Assembly.GetName().Version?.ToString();

    protected HttpClient _httpClient;
    protected JsonSerializerOptions _jsonOptions;

    protected DfClient()
    {
        _httpClient = new(SharedHandler, false)
        {
            BaseAddress = new("https://www.diving-fish.com/")
        };
        _httpClient.DefaultRequestHeaders.UserAgent.Add(new("pjkuma-lemonkuma", UserAgentVersion));
        _jsonOptions = SharedJsonOptions;
    }

    protected async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await _httpClient.GetAsync(path, cancellationToken);
        return await ReadResultAsync<T>(response, cancellationToken);
    }

    protected async Task<HttpResponseMessage> PostAsync<TValue>(string path, TValue value,
        CancellationToken cancellationToken = default)
    {
        HttpResponseMessage response = await _httpClient.PostAsJsonAsync(path, value, _jsonOptions, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return response;
    }

    protected async Task<TResult> PostAsync<TValue, TResult>(string path, TValue value,
        CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response =
            await _httpClient.PostAsJsonAsync(path, value, _jsonOptions, cancellationToken);
        return await ReadResultAsync<TResult>(response, cancellationToken);
    }

    private async Task<T> ReadResultAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<T>(_jsonOptions, cancellationToken) ??
               throw new InvalidOperationException("Failed to deserialize response");
    }

    // The backend always pairs an error body with a non-2xx status (never a 200 wrapping a
    // status:"error" payload), so branching on the status code is enough — no need to guess at
    // the body shape the way Union<T, StatusResponse> did.
    protected async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string? message = null;
        try
        {
            StatusResponse? status =
                await response.Content.ReadFromJsonAsync<StatusResponse>(_jsonOptions, cancellationToken);
            message = status?.ErrorMessage;
        }
        catch (JsonException)
        {
        }

        throw new HttpRequestException(
            message ?? $"Request failed with status code {(int)response.StatusCode}.", null, response.StatusCode);
    }

    private record StatusResponse
    {
        [JsonPropertyName("status")]
        public ResponseStatus? Status { get; set; }

        // Most auth failures use "message"; the Developer-Token path's is_developer() check
        // uses "msg" instead. Accept both rather than silently losing the message on one path.
        [JsonPropertyName("message")]
        public string? Message { get; set; }

        [JsonPropertyName("msg")]
        public string? Msg { get; set; }

        [JsonIgnore]
        public string? ErrorMessage => Message ?? Msg;
    }
}
