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
        await ApiErrors.Upstream(() => clients.CreateResource().GetMessagesAsync(cancellationToken),
            "DivingFish content read failed");

    [HttpGet("/api/upstream/divingfish/advertisements")]
    [RequireScope(Scope.ProfileRead)]
    public async Task<JsonElement> Advertisements(CancellationToken cancellationToken) =>
        await ApiErrors.Upstream(() => clients.CreateResource().GetAdvertisementsAsync(cancellationToken),
            "DivingFish content read failed");

    [HttpGet("/api/upstream/divingfish/token-available")]
    [RequireScope(Scope.ProfileRead)]
    public async Task<object> TokenAvailable(string? import_token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(import_token))
        {
            throw ApiErrors.InvalidArgument("import_token is required.");
        }

        return await ApiErrors.Upstream<object>(async () =>
        {
            try
            {
                bool available = await clients.CreatePersonal(import_token).IsTokenAvailableAsync(cancellationToken);
                return new { available };
            }
            catch (DfApiException exception) when (exception.StatusCode is { } status && (int)status is >= 400 and < 500)
            {
                return new { available = false };
            }
        }, "DivingFish token check failed");
    }
}
