using Lemonkuma.Prober.DivingFish.Auth;
using Lemonkuma.Prober.Lxns.Auth;
using Microsoft.Extensions.DependencyInjection;

namespace Lemonkuma.Prober.Authorization.Hosting;

/// <summary>
/// Logs which providers are usable and whether their issuers answer. Never stops the host: an
/// unreachable upstream should only disable that provider's flows.
/// </summary>
public sealed class ProviderStartupValidator(
    ProviderRuntime runtime,
    IServiceProvider services,
    ILogger<ProviderStartupValidator> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        foreach (string provider in new[] { "DivingFish", "Lxns" })
        {
            ProviderStatus status = runtime.Get(provider);
            if (!status.Enabled)
            {
                logger.LogWarning("Provider {Provider} disabled: {Reason}", provider, status.Reason);
                continue;
            }

            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                if (provider == "DivingFish")
                {
                    DfOAuthClient client = services.GetRequiredService<DfOAuthClient>();
                    await client.GetMetadataAsync(timeout.Token);
                }
                else
                {
                    LxnsOAuthClient client = services.GetRequiredService<LxnsOAuthClient>();
                    await client.GetMetadataAsync(timeout.Token);
                }

                logger.LogInformation("Provider {Provider} is enabled and its issuer answered.", provider);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Provider {Provider} is configured but its issuer did not answer.", provider);
            }
        }
    }
}
