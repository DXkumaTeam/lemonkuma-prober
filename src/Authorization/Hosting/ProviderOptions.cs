using Microsoft.Extensions.Options;

namespace Lemonkuma.Prober.Authorization.Hosting;

/// <summary>Raw <c>Providers:*</c> configuration; a provider without credentials is disabled.</summary>
public sealed class ProviderOptions
{
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    public string? Scope { get; set; }
    public string? RedirectUri { get; set; }
    public string? BaseAddress { get; set; }
}

public sealed class ProvidersOptions
{
    public ProviderOptions? DivingFish { get; set; }
    public ProviderOptions? Lxns { get; set; }

    /// <summary>Data-plane upstream timeout; the bot contract asks for 3 seconds.</summary>
    public int RequestTimeoutSeconds { get; set; } = 3;
}

public enum ProviderAvailability
{
    Enabled,
    Disabled,
}

public sealed record ProviderStatus(ProviderAvailability Availability, string? Reason)
{
    public bool Enabled => Availability == ProviderAvailability.Enabled;
}

/// <summary>Decides once, at startup, whether each upstream can be used.</summary>
public sealed class ProviderRuntime
{
    private readonly Dictionary<string, ProviderStatus> _status;

    public ProviderRuntime(IOptions<ProvidersOptions> configured)
    {
        ProvidersOptions options = configured.Value;
        _status = new()
        {
            ["DivingFish"] = Evaluate(options.DivingFish, redirectRequired: false),
            ["Lxns"] = Evaluate(options.Lxns, redirectRequired: true),
        };
    }

    public ProviderStatus Get(string provider) =>
        _status.TryGetValue(provider, out ProviderStatus? status)
            ? status
            : new(ProviderAvailability.Disabled, "unknown provider");

    private static ProviderStatus Evaluate(ProviderOptions? provider, bool redirectRequired)
    {
        if (provider is null)
        {
            return new(ProviderAvailability.Disabled, "not configured");
        }

        if (string.IsNullOrWhiteSpace(provider.ClientId) || string.IsNullOrWhiteSpace(provider.ClientSecret))
        {
            return new(ProviderAvailability.Disabled, "client_id or client_secret missing");
        }

        if (redirectRequired && !Uri.TryCreate(provider.RedirectUri, UriKind.Absolute, out _))
        {
            return new(ProviderAvailability.Disabled, "redirect_uri missing");
        }

        return new(ProviderAvailability.Enabled, null);
    }
}

public sealed class ProviderDisabledException(string provider, string? reason)
    : Exception($"The {provider} provider is disabled{(reason is null ? "." : $": {reason}.")}")
{
    public string ProviderName { get; } = provider;
    public string? Reason { get; } = reason;
}
