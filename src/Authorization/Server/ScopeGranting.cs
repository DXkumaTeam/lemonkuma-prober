using Lemonkuma.Prober.Persistence;

namespace Lemonkuma.Prober.Authorization.Server;

public static class ScopeWire
{
    public const string ProfileRead = "profile.read";
    public const string RecordsRead = "records.read";
    public const string RecordsWrite = "records.write";
    public const string SyncTrigger = "sync.trigger";

    public static readonly string[] All = [ProfileRead, RecordsRead, RecordsWrite, SyncTrigger];

    public static string ToWire(Scope scope) => scope switch
    {
        Scope.ProfileRead => ProfileRead,
        Scope.RecordsRead => RecordsRead,
        Scope.RecordsWrite => RecordsWrite,
        Scope.SyncTrigger => SyncTrigger,
        _ => throw new ArgumentOutOfRangeException(nameof(scope)),
    };

    public static bool TryParse(string value, out Scope scope)
    {
        scope = value switch
        {
            ProfileRead => Scope.ProfileRead,
            RecordsRead => Scope.RecordsRead,
            RecordsWrite => Scope.RecordsWrite,
            SyncTrigger => Scope.SyncTrigger,
            _ => (Scope)(-1),
        };
        return (int)scope >= 0;
    }

    /// <summary>Writes need the app reviewed; reads are granted on registration.</summary>
    public static bool IsWrite(Scope scope) => scope is Scope.RecordsWrite or Scope.SyncTrigger;

    public static IReadOnlyList<Scope> ParseRequested(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        List<Scope> scopes = [];
        foreach (string part in raw.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryParse(part, out Scope scope))
            {
                throw OAuthException.InvalidScope($"Unknown scope '{part}'.");
            }

            if (!scopes.Contains(scope))
            {
                scopes.Add(scope);
            }
        }

        return scopes;
    }

    public static string Canonicalize(IEnumerable<Scope> scopes) =>
        string.Join(' ', scopes.Distinct().OrderBy(x => x).Select(ToWire));

    public static IReadOnlyList<Scope> ParseCanonical(string canonical) => ParseRequested(canonical);

    /// <summary>Applies the app's registered scopes and the review gate to a request.</summary>
    public static IReadOnlyList<Scope> Grant(App app, IReadOnlyList<Scope> requested)
    {
        List<Scope> registered = app.Scopes.Select(x => x.Scope).ToList();
        IEnumerable<Scope> granted = requested.Count == 0 ? registered : requested;

        return granted
            .Where(registered.Contains)
            .Where(x => app.ReviewState == ReviewState.Approved || !IsWrite(x))
            .OrderBy(x => x)
            .ToList();
    }
}
