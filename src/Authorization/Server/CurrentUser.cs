using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lemonkuma.Prober.Authorization.Server;

public interface ICurrentUser
{
    /// <summary>Returns the signed-in user, or null.</summary>
    Task<User?> GetAsync(HttpRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Placeholder session: <c>X-Kuma-User</c> carries a user id or display name until host sign-in lands in #16.
/// </summary>
public sealed class HeaderCurrentUser(ProberDbContext context) : ICurrentUser
{
    public const string HeaderName = "X-Kuma-User";

    public async Task<User?> GetAsync(HttpRequest request, CancellationToken cancellationToken = default)
    {
        string? value = request.Headers[HeaderName];
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (Guid.TryParse(value, out Guid id))
        {
            return await context.Users.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        }

        return await context.Users.FirstOrDefaultAsync(x => x.DisplayName == value, cancellationToken);
    }
}
