using Lemonkuma.Prober.Api;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.DivingFish;
using Lemonkuma.Prober.DivingFish.Models;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics;

namespace Lemonkuma.Prober.Controllers;

/// <summary>Public DivingFish liveness/sample reads, behind a caller token, for incident triage.</summary>
[ApiController]
public sealed class UpstreamSelfCheckController(DfResourceClient client) : ControllerBase
{
    [HttpGet("/api/upstream/divingfish/self-check")]
    [RequireScope(Scope.ProfileRead)]
    public async Task<object> Check(CancellationToken cancellationToken)
    {
        long started = Stopwatch.GetTimestamp();
        try
        {
            string alive = await client.GetAliveCheckAsync(cancellationToken);
            PlayerData data = await client.GetTestDataAsync(cancellationToken);
            return new
            {
                alive,
                test_data = new
                {
                    account_name = data.AccountName,
                    nickname = data.Name,
                    record_count = data.Records.Count,
                },
                elapsed_ms = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            };
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            throw ApiErrors.UpstreamError($"DivingFish self-check failed: {exception.Message}");
        }
    }
}
