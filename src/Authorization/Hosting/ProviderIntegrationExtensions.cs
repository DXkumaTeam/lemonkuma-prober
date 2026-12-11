using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.DivingFish;
using Lemonkuma.Prober.DivingFish.Auth;
using Lemonkuma.Prober.Lxns.Auth;
using Lemonkuma.Prober.Lxns;
using Lemonkuma.Prober.Sync;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Lemonkuma.Prober.Authorization.Hosting;

public static class ProviderIntegrationExtensions
{
    public const string SectionName = "Providers";

    /// <summary>
    /// Registers both upstream authorizers and their clients. Missing credentials disable a provider
    /// instead of failing startup, so a Personal-Token-only deployment can run with an empty section.
    /// Registration is lazy: factories read the final configuration when first resolved.
    /// </summary>
    public static IServiceCollection AddProviderIntegration(this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<ProvidersOptions>(configuration.GetSection(SectionName));
        services.AddSingleton<ProviderRuntime>();
        services.AddScoped<BindingSessions>();
        services.AddSingleton<ProviderAuthorizerResolver>();
        services.AddScoped<ProviderLinkStore>();
        services.AddScoped<ProviderTokenStore>();
        services.AddScoped<DfResourceClient>(sp =>
            new(null, UpstreamRequestPolicy.Timeout(Options(sp).RequestTimeoutSeconds)));
        services.AddScoped<ILxnsKeyProbe, LxnsKeyProbe>();
        services.AddScoped<LxnsImportService>();
        services.AddSingleton<SyncLocks>();
        services.AddScoped<ProviderSnapshotSourceFactory>();
        services.AddScoped<RecordSyncService>();
        services.AddHostedService<ProviderStartupValidator>();
        services.TryAddSingleton(TimeProvider.System);

        services.AddSingleton<DfOAuthClient>(sp => BuildDfClient(sp)!);
        services.AddSingleton<DivingFishAuthorizer>(sp => BuildDfAuthorizer(sp)!);
        services.AddSingleton<LxnsOAuthClient>(sp => BuildLxnsClient(sp)!);
        services.AddSingleton<LxnsAuthorizer>(sp => BuildLxnsAuthorizer(sp)!);

        return services;
    }

    private static ProvidersOptions Options(IServiceProvider sp) =>
        sp.GetRequiredService<IOptions<ProvidersOptions>>().Value;

    private static DfOAuthClient? BuildDfClient(IServiceProvider sp)
    {
        ProviderOptions? configured = Options(sp).DivingFish;
        if (!sp.GetRequiredService<ProviderRuntime>().Get("DivingFish").Enabled)
        {
            return null;
        }

        DfOAuthOptions options = new()
        {
            ClientId = configured!.ClientId!,
            ClientSecret = configured.ClientSecret!,
            Scope = configured.Scope ?? "prober.records.read",
            BaseAddress = ParseBaseAddress(configured.BaseAddress, new("https://auth.diving-fish.com/")),
        };
        return new(options, null, sp.GetRequiredService<TimeProvider>());
    }

    private static DivingFishAuthorizer? BuildDfAuthorizer(IServiceProvider sp)
    {
        DfOAuthClient? client = sp.GetService<DfOAuthClient>();
        if (client is null)
        {
            return null;
        }

        return new(client, Options(sp).DivingFish!.ClientId!, sp.GetRequiredService<TimeProvider>());
    }

    private static LxnsOAuthClient? BuildLxnsClient(IServiceProvider sp)
    {
        ProviderOptions? configured = Options(sp).Lxns;
        if (!sp.GetRequiredService<ProviderRuntime>().Get("Lxns").Enabled)
        {
            return null;
        }

        LxnsOAuthOptions options = new()
        {
            ClientId = configured!.ClientId!,
            ClientSecret = configured.ClientSecret!,
            RedirectUri = new Uri(configured.RedirectUri!),
            Scope = configured.Scope ?? "openid read_player",
            BaseAddress = ParseBaseAddress(configured.BaseAddress, new("https://maimai.lxns.net/")),
        };
        return new(options, null, sp.GetRequiredService<TimeProvider>());
    }

    private static LxnsAuthorizer? BuildLxnsAuthorizer(IServiceProvider sp)
    {
        LxnsOAuthClient? client = sp.GetService<LxnsOAuthClient>();
        if (client is null)
        {
            return null;
        }

        ProviderOptions configured = Options(sp).Lxns!;
        LxnsOAuthOptions options = new()
        {
            ClientId = configured.ClientId!,
            ClientSecret = configured.ClientSecret!,
            RedirectUri = new Uri(configured.RedirectUri!),
            Scope = configured.Scope ?? "openid read_player",
            BaseAddress = ParseBaseAddress(configured.BaseAddress, new("https://maimai.lxns.net/")),
        };
        return new(client, options, sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<ILogger<LxnsAuthorizer>>());
    }

    private static Uri ParseBaseAddress(string? configured, Uri fallback) =>
        Uri.TryCreate(configured, UriKind.Absolute, out Uri? parsed) ? parsed : fallback;

    /// <summary>Routes use the provider's lowercase name.</summary>
    public static ProberType? ParseProvider(string value) => value.ToLowerInvariant() switch
    {
        "divingfish" or "df" => ProberType.DivingFish,
        "lxns" => ProberType.Lxns,
        _ => null,
    };
}
