using Lemonkuma.Prober.Api;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Persistence;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lemonkuma.Prober.Authorization;

public static class OAuthServerExtensions
{
    public static IServiceCollection AddOAuthServer(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<OAuthOptions>(configuration.GetSection(OAuthOptions.SectionName));
        services.AddDataProtection();
        services.TryAddSingleton(TimeProvider.System);

        services.AddSingleton<SecretProtector>();
        services.AddSingleton<IIssuerProvider, IssuerProvider>();

        services.AddScoped<ICurrentUser, HeaderCurrentUser>();
        services.AddScoped<ClientAuthenticator>();
        services.AddScoped<UserDirectory>();
        services.AddScoped<GrantStore>();
        services.AddScoped<SigningKeyService>();
        services.AddScoped<AccessTokenService>();
        services.AddScoped<AuthorizationCodeService>();
        services.AddScoped<DeviceCodeService>();
        services.AddScoped<TokenGrantService>();
        services.AddScoped<AuthorizeService>();
        services.AddScoped<QuotaService>();
        services.AddScoped<BearerAuthService>();
        services.AddScoped<PersonalTokenService>();
        services.AddScoped<SubjectResolver>();
        services.TryAddSingleton<PersonalRateLimiter>();

        return services;
    }
}
