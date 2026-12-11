using Lemonkuma.Prober.Persistence;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using User = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Tests;

/// <summary>Throwaway users and personal tokens for API tests that only need a caller.</summary>
internal static class PersonalTokens
{
    /// <summary>Creates a user whose display name is exactly <paramref name="name"/> (admin lists match on it).</summary>
    public static async Task<User> CreateUserAsync(this OAuthFactory factory, string name)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        User user = new() { DisplayName = name };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }

    public static async Task<string> IssueAsync(this OAuthFactory factory, User user)
    {
        HttpClient client = factory.NewClient();
        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());
        HttpResponseMessage response = await client.PostAsync("/api/personal-token",
            new FormUrlEncodedContent([]));
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("token").GetString()!;
    }

    /// <summary>A fresh user and its personal token, for tests that only need a caller.</summary>
    public static async Task<string> IssueToNewUserAsync(this OAuthFactory factory, string name)
    {
        User user = await factory.CreateUserAsync(name);
        return await factory.IssueAsync(user);
    }
}
