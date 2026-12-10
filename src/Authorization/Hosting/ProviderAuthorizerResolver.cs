using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.DivingFish.Auth;
using Lemonkuma.Prober.Lxns.Auth;
using Microsoft.Extensions.DependencyInjection;

namespace Lemonkuma.Prober.Authorization.Hosting;

/// <summary>Resolves one authorizer per provider; disabled providers get a sentinel instead of null.</summary>
public sealed class ProviderAuthorizerResolver(IServiceProvider services, ProviderRuntime runtime)
{
    public IProviderAuthorizer Get(ProberType provider) => provider switch
    {
        ProberType.DivingFish => (IProviderAuthorizer?)services.GetService<DivingFishAuthorizer>() ??
            new DisabledProviderAuthorizer(provider, runtime.Get("DivingFish").Reason),
        ProberType.Lxns => (IProviderAuthorizer?)services.GetService<LxnsAuthorizer>() ??
            new DisabledProviderAuthorizer(provider, runtime.Get("Lxns").Reason),
        _ => new DisabledProviderAuthorizer(provider, "unknown provider"),
    };

    public ProviderStatus StatusFor(ProberType provider) => runtime.Get(provider.ToString());
}
