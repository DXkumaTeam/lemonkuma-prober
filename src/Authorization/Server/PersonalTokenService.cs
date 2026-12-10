using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.Security.Cryptography;

namespace Lemonkuma.Prober.Authorization.Server;

public sealed record PersonalTokenIssue(string Token, DateTimeOffset ExpiresAt);

/// <summary>
/// Personal tokens are hashed at rest and exist at most one active row per user; issuing a new one
/// (rotation) revokes the old.
/// </summary>
public sealed class PersonalTokenService(
    ProberDbContext context,
    TimeProvider time,
    IOptions<OAuthOptions> options)
{
    public async Task<PersonalTokenIssue> IssueAsync(User user, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = time.GetUtcNow();
        List<PersonalToken> active = await context.PersonalTokens
            .Where(x => x.UserId == user.Id && x.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (PersonalToken row in active)
        {
            row.RevokedAt = now;
        }

        string token = "lpt_" + Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        DateTimeOffset expiresAt = now.AddDays(options.Value.PersonalTokenLifetimeDays);
        context.PersonalTokens.Add(new PersonalToken
        {
            UserId = user.Id,
            TokenHash = TokenHasher.Hash(token),
            ExpiresAt = expiresAt,
        });
        await context.SaveChangesAsync(cancellationToken);
        return new(token, expiresAt);
    }

    public async Task<bool> RevokeAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        List<PersonalToken> active = await context.PersonalTokens
            .Where(x => x.UserId == userId && x.RevokedAt == null)
            .ToListAsync(cancellationToken);
        if (active.Count == 0)
        {
            return false;
        }

        DateTimeOffset now = time.GetUtcNow();
        foreach (PersonalToken row in active)
        {
            row.RevokedAt = now;
        }

        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<(User User, DateTimeOffset ExpiresAt)?> ValidateAsync(string token,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = time.GetUtcNow();
        PersonalToken? row = await context.PersonalTokens
            .Include(x => x.User)
            .SingleOrDefaultAsync(x => x.TokenHash == TokenHasher.Hash(token), cancellationToken);

        if (row?.User is null || row.RevokedAt is not null || row.ExpiresAt <= now)
        {
            return null;
        }

        return (row.User, row.ExpiresAt);
    }
}
