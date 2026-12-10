using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Lemonkuma.Prober.Authorization.Server;

/// <summary>Consent-page checks shared by the GET render and the POST decision.</summary>
public sealed record AuthorizeRequest(
    App App,
    User User,
    string RedirectUri,
    string? State,
    string CodeChallenge,
    string? Nonce,
    string Scope);

public sealed class AuthorizeService(
    ProberDbContext context,
    ICurrentUser currentUser,
    GrantStore grants,
    IOptions<OAuthOptions> options)
{
    public const string ResponseType = "code";

    /// <summary>Validates and resolves the request; throws redirect-able <see cref="OAuthException"/>s.</summary>
    public async Task<AuthorizeRequest> ResolveAsync(HttpRequest request, string responseType, string clientId,
        string redirectUri, string? state, string? codeChallenge, string? codeChallengeMethod, string? nonce,
        string scope, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(clientId))
        {
            throw OAuthException.InvalidRequest("client_id is required.");
        }

        App? app = await context.Apps
            .Include(x => x.Scopes)
            .Include(x => x.RedirectUris)
            .SingleOrDefaultAsync(x => x.ClientId == clientId, cancellationToken)
            ?? throw OAuthException.InvalidRequest("Unknown client_id.");

        if (responseType != ResponseType)
        {
            throw new OAuthException(System.Net.HttpStatusCode.BadRequest, OAuthError.UnsupportedResponseType,
                "Only response_type=code is supported.");
        }

        if (string.IsNullOrEmpty(redirectUri) || app.RedirectUris.All(x => x.Uri != redirectUri))
        {
            throw OAuthException.InvalidRequest("redirect_uri is not registered for this client.");
        }

        if (!options.Value.ThirdPartyAppsEnabled)
        {
            throw new OAuthException(System.Net.HttpStatusCode.BadRequest, OAuthError.UnauthorizedClient,
                "Third-party apps are disabled on this instance.");
        }

        if (string.IsNullOrEmpty(state))
        {
            throw OAuthException.InvalidRequest("state is required.");
        }

        if (string.IsNullOrEmpty(codeChallenge))
        {
            throw OAuthException.InvalidRequest("code_challenge is required (PKCE S256).");
        }

        if (codeChallengeMethod is not null and not "S256")
        {
            throw OAuthException.InvalidRequest("Only code_challenge_method=S256 is supported.");
        }

        IReadOnlyList<Scope> requested = ScopeWire.ParseRequested(scope);
        IReadOnlyList<Scope> granted = ScopeWire.Grant(app, requested);
        if (granted.Count == 0)
        {
            throw OAuthException.InvalidScope("No granted scope remains for this request.");
        }

        User? user = await currentUser.GetAsync(request, cancellationToken)
            ?? throw OAuthException.Unauthorized();

        return new(app, user, redirectUri, state, codeChallenge, nonce, ScopeWire.Canonicalize(granted));
    }

    public async Task<PersistenceAuthorization> ApproveAsync(AuthorizeRequest request, IReadOnlyList<Scope> scopes,
        string? externalId, string? bindingLabel, CancellationToken cancellationToken = default)
    {
        string? subjectRef = string.IsNullOrWhiteSpace(externalId)
            ? null
            : UserDirectory.RefFor(request.App.ClientId, externalId);

        return await grants.UpsertAsync(request.User, request.App, scopes, subjectRef, bindingLabel,
            cancellationToken);
    }
}
