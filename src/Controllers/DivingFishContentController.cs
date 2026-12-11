using Lemonkuma.Prober.Api;
using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.DivingFish;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace Lemonkuma.Prober.Controllers;

/// <summary>Public DivingFish content reads, passed through behind a caller token.</summary>
[ApiController]
public sealed class DivingFishContentController(DfClientFactory clients) : ControllerBase
{
    [HttpGet("/api/upstream/divingfish/messages")]
    [RequireScope(Scope.ProfileRead)]
    public async Task<List<JsonElement>> Messages(CancellationToken cancellationToken) =>
        await Guard(() => clients.Resource().GetMessagesAsync(cancellationToken));

    [HttpGet("/api/upstream/divingfish/advertisements")]
    [RequireScope(Scope.ProfileRead)]
    public async Task<JsonElement> Advertisements(CancellationToken cancellationToken) =>
        await Guard(() => clients.Resource().GetAdvertisementsAsync(cancellationToken));

    [HttpGet("/api/upstream/divingfish/token-available")]
    [RequireScope(Scope.ProfileRead)]
    public async Task<object> TokenAvailable(string? token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw ApiErrors.InvalidArgument("token is required.");
        }

        try
        {
            bool available = await clients.Personal(token).IsTokenAvailableAsync(cancellationToken);
            return new { available };
        }
        catch (DfApiException exception) when (exception.StatusCode is { } status && (int)status is >= 400 and < 500)
        {
            return new { available = false };
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            throw ApiErrors.UpstreamError($"DivingFish token check failed: {exception.Message}");
        }
    }

    private static async Task<T> Guard<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            throw ApiErrors.UpstreamError($"DivingFish content read failed: {exception.Message}");
        }
    }
}
