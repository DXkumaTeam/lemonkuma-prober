using System.Net;
using System.Text;

namespace Lemonkuma.Prober.Tests;

internal sealed record RecordedRequest(HttpMethod Method, string Path, string? Body, string? MediaType,
    string? Authorization);

/// <summary>
/// Answers requests from a queue of responders and records what was sent, so tests can assert on
/// the wire shape without a server.
/// </summary>
internal sealed class RecordingHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responders = new();

    public List<RecordedRequest> Requests { get; } = [];

    public void Respond(HttpStatusCode statusCode = HttpStatusCode.OK, string json = "{}") =>
        _responders.Enqueue(_ => new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string? body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new(request.Method, request.RequestUri!.AbsolutePath, body,
            request.Content?.Headers.ContentType?.MediaType,
            request.Headers.Authorization?.ToString()));
        return _responders.Dequeue()(request);
    }
}
