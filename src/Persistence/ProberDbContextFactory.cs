using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Lemonkuma.Prober.Persistence;

/// <summary>Design-time only: migrations are generated against PostgreSQL (ADR-0008).</summary>
public sealed class ProberDbContextFactory : IDesignTimeDbContextFactory<ProberDbContext>
{
    public ProberDbContext CreateDbContext(string[] args)
    {
        string connection = Environment.GetEnvironmentVariable("LEMONKUMA_DB")
            ?? "Host=localhost;Database=lemonkuma;Username=lemonkuma;Password=lemonkuma";

        DbContextOptions<ProberDbContext> options = new DbContextOptionsBuilder<ProberDbContext>()
            .UseNpgsql(connection)
            .Options;
        SecretProtector protector = new(
            DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(Path.GetTempPath(), "lemonkuma-keys"))));
        return new(options, protector);
    }
}
