using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lemonkuma.Prober.Authorization.Server;

/// <summary>Resolves the three <c>on-behalf-of</c> subject forms against users and their bindings.</summary>
public sealed class UserDirectory(ProberDbContext context)
{
    public static string RefFor(string clientId, string externalId) =>
        TokenHasher.Hash($"{clientId}:{externalId}");

    /// <summary>The subject key, accepting the bot contract's <c>subject_ref</c> spelling as a fallback.</summary>
    public static string SubjectFrom(IFormCollection form)
    {
        string subject = form["subject"].ToString();
        return string.IsNullOrEmpty(subject) ? form["subject_ref"].ToString() : subject;
    }

    public async Task<PersistenceAuthorization?> ResolveAsync(App app, string subject,
        CancellationToken cancellationToken = default)
    {
        (string kind, string value) = subject.Split(':', 2) is [string k, string v]
            ? (k, v)
            : ("", "");

        PersistenceAuthorization? authorization = kind switch
        {
            "sub" when Guid.TryParse(value, out Guid userId) => await context.Authorizations
                .SingleOrDefaultAsync(x => x.AppId == app.Id && x.UserId == userId, cancellationToken),
            "ref" => await context.Authorizations
                .SingleOrDefaultAsync(x => x.AppId == app.Id && x.SubjectRef == value, cancellationToken),
            "username" => await context.Authorizations
                .Include(x => x.User)
                .SingleOrDefaultAsync(x => x.AppId == app.Id && x.User!.DisplayName == value, cancellationToken),
            _ => null,
        };

        return authorization is { RevokedAt: null } ? authorization : null;
    }
}
