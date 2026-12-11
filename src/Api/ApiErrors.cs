using System.Text.Json.Serialization;

namespace Lemonkuma.Prober.Api;

/// <summary>Uniform data-plane error body; <c>request_id</c> also mirrors <c>X-Request-Id</c>.</summary>
public sealed record ApiErrorBody(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("request_id")] string RequestId,
    [property: JsonPropertyName("details")] object? Details = null);

public static class ApiErrorCodes
{
    public const string Masked = "MASKED";
    public const string NotFound = "NOT_FOUND";
    public const string Unauthenticated = "UNAUTHENTICATED";
    public const string Forbidden = "FORBIDDEN";
    public const string InvalidArgument = "INVALID_ARGUMENT";
    public const string AmbiguousSong = "AMBIGUOUS_SONG";
    public const string ConsentRequired = "CONSENT_REQUIRED";
    public const string UpstreamError = "UPSTREAM_ERROR";
    public const string RateLimited = "RATE_LIMITED";
}

/// <summary>Thrown by data endpoints; the middleware turns it into the uniform body.</summary>
public sealed class ApiErrorException(int statusCode, string code, string message, object? details = null)
    : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
    public object? Details { get; } = details;
}

public static class ApiErrors
{
    public static ApiErrorException Masked(string message = "The target player's data is masked.",
        object? details = null) => new(403, ApiErrorCodes.Masked, message, details);

    public static ApiErrorException NotFound(string message = "The requested resource was not found.",
        object? details = null) => new(404, ApiErrorCodes.NotFound, message, details);

    public static ApiErrorException Unauthenticated(string message = "The access token is missing or invalid.",
        object? details = null) => new(401, ApiErrorCodes.Unauthenticated, message, details);

    public static ApiErrorException Forbidden(string message = "The required scope is missing.",
        object? details = null) => new(403, ApiErrorCodes.Forbidden, message, details);

    public static ApiErrorException InvalidArgument(string message = "An argument is invalid.",
        object? details = null) => new(400, ApiErrorCodes.InvalidArgument, message, details);

    /// <summary>The id exists as both SD and DX; the caller must pass <c>song_type</c>.</summary>
    public static ApiErrorException AmbiguousSong(object? details = null) =>
        new(409, ApiErrorCodes.AmbiguousSong,
            "The song id exists as both standard and DX; pass song_type.", details);

    public static ApiErrorException ConsentRequired(string message = "The user has not granted consent.",
        object? details = null) => new(409, ApiErrorCodes.ConsentRequired, message, details);

    public static ApiErrorException UpstreamError(string message = "The upstream provider failed.",
        object? details = null) => new(502, ApiErrorCodes.UpstreamError, message, details);

    public static ApiErrorException RateLimited(string message = "The quota is exhausted.",
        object? details = null) => new(429, ApiErrorCodes.RateLimited, message, details);

    /// <summary>Projects a transport/timeout failure of an upstream client onto the 502 envelope.</summary>
    public static async Task<T> Upstream<T>(Func<Task<T>> action, string what)
    {
        try
        {
            return await action();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            throw UpstreamError($"{what}: {exception.Message}");
        }
    }

    /// <summary>Writes the same shape directly; used where a filter already owns the response.</summary>
    public static void Write(HttpContext context, int statusCode, string code, string message,
        object? details = null)
    {
        context.Response.StatusCode = statusCode;
        context.Response.WriteAsJsonAsync(new ApiErrorBody(code, message, context.TraceIdentifier, details))
            .GetAwaiter().GetResult();
    }
}

/// <summary>Data-plane prefixes that get the uniform envelope instead of OAuth or JSON-RPC bodies.</summary>
public static class ApiErrorPaths
{
    private static readonly PathString[] Prefixes = ["/players", "/links", "/api"];

    public static bool IsDataPath(PathString path) =>
        Prefixes.Any(prefix => path.StartsWithSegments(prefix));
}

/// <summary>
/// Tags every data-plane response with a request id and converts <see cref="ApiErrorException"/> into
/// the uniform body. Trace identifiers already flow into framework logs; the error log adds the code.
/// </summary>
public sealed class ApiErrorMiddleware(RequestDelegate next, ILogger<ApiErrorMiddleware> logger)
{
    private const string Header = "X-Request-Id";

    public async Task InvokeAsync(HttpContext context)
    {
        string requestId = RequestId(context);
        context.TraceIdentifier = requestId;
        context.Response.Headers[Header] = requestId;

        try
        {
            await next(context);
        }
        catch (ApiErrorException exception)
        {
            logger.LogWarning(exception, "API error {Code} for {Path} (request {RequestId})",
                exception.Code, context.Request.Path, requestId);
            if (context.Response.HasStarted)
            {
                return;
            }

            context.Response.Clear();
            context.Response.Headers[Header] = requestId;
            context.Response.StatusCode = exception.StatusCode;
            await context.Response.WriteAsJsonAsync(
                new ApiErrorBody(exception.Code, exception.Message, requestId, exception.Details));
        }
    }

    private static string RequestId(HttpContext context)
    {
        string? incoming = context.Request.Headers[Header];
        return !string.IsNullOrWhiteSpace(incoming) && incoming.Length <= 64
            ? incoming
            : context.TraceIdentifier;
    }
}
