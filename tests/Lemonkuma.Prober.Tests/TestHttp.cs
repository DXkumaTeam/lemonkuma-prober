using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Common;
using System.Net;
using System.Text;

namespace Lemonkuma.Prober.Tests;

internal sealed record RecordedRequest(HttpMethod Method, string Path, string Query, string? Body, string? MediaType,
    string? Authorization, string? UserToken, string? ImportToken, string? IfNoneMatch);

/// <summary>
/// Answers requests from a queue of responders and records what was sent, so tests can assert on
/// the wire shape without a server.
/// </summary>
internal sealed class RecordingHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>>
        _responders = new();

    public List<RecordedRequest> Requests { get; } = [];

    public void Reset()
    {
        _responders.Clear();
        Requests.Clear();
    }

    public void Respond(HttpStatusCode statusCode = HttpStatusCode.OK, string json = "{}", string? etag = null) =>
        _responders.Enqueue((_, _) =>
        {
            HttpResponseMessage response = new(statusCode)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            if (etag is not null)
            {
                response.Headers.ETag = new(etag);
            }

            return Task.FromResult(response);
        });

    /// <summary>Waits longer than a (test-shortened) client timeout before answering.</summary>
    public void DelayThenRespond(TimeSpan delay, HttpStatusCode statusCode = HttpStatusCode.OK,
        string json = "{}") =>
        _responders.Enqueue(async (_, cancellationToken) =>
        {
            await Task.Delay(delay, cancellationToken);
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string? body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new(request.Method, request.RequestUri!.AbsolutePath, request.RequestUri.Query, body,
            request.Content?.Headers.ContentType?.MediaType,
            request.Headers.Authorization?.ToString(),
            request.Headers.TryGetValues("X-User-Token", out IEnumerable<string>? token)
                ? token.Single()
                : null,
            request.Headers.TryGetValues("Import-Token", out IEnumerable<string>? importToken)
                ? importToken.Single()
                : null,
            request.Headers.IfNoneMatch.Count > 0 ? request.Headers.IfNoneMatch.ToString() : null));
        return await _responders.Dequeue()(request, cancellationToken);
    }
}

/// <summary>Hands out queued tokens and counts invalidations; only the token path is implemented.</summary>
internal sealed class FakeAuthorizer(ProberType provider, params string[] tokens) : IProviderAuthorizer
{
    private readonly Queue<string> _tokens = new(tokens);

    public int Invalidations { get; private set; }

    public ProberType Provider => provider;

    public Task<ProviderToken> GetAccessTokenAsync(ProviderLink link, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ProviderToken(_tokens.Dequeue(), DateTimeOffset.UtcNow.AddMinutes(5)));

    public void Invalidate(ProviderLink link) => Invalidations++;

    public Task<BindingStart> BeginBindingAsync(string userId, string bindingLabel,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<ProviderBindingState> PollBindingAsync(BindingStart binding,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<ProviderLinkState> ProbeAsync(ProviderLink link,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task RevokeAsync(ProviderLink link, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
