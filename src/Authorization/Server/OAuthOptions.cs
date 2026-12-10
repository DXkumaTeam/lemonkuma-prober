namespace Lemonkuma.Prober.Authorization.Server;

public sealed class OAuthOptions
{
    public const string SectionName = "OAuth";

    /// <summary>Absolute issuer base; falls back to the request's scheme and host.</summary>
    public string? Issuer { get; set; }

    public TimeSpan CodeLifetime { get; set; } = TimeSpan.FromSeconds(60);
    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(15);
    public TimeSpan OnBehalfOfLifetime { get; set; } = TimeSpan.FromMinutes(5);
    public TimeSpan DeviceCodeLifetime { get; set; } = TimeSpan.FromMinutes(10);
    public TimeSpan RefreshTokenLifetime { get; set; } = TimeSpan.FromDays(30);
    public TimeSpan KeyRotationAge { get; set; } = TimeSpan.FromDays(7);
    public TimeSpan KeyRetention { get; set; } = TimeSpan.FromDays(1);
    public int DeviceIntervalSeconds { get; set; } = 5;

    public int DataCallsPerUserPerDay { get; set; } = 200;
    public int DataCallsPerAppPerDayBase { get; set; } = 1000;
    public int DataCallsPerAppPerDayPerUser { get; set; } = 20;
    public int ExchangesPerUserPerHour { get; set; } = 60;
    public int ExchangesPerAppPerHour { get; set; } = 3000;
}
