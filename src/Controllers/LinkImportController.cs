using Lemonkuma.Prober.Api;
using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Lxns;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;
using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;

namespace Lemonkuma.Prober.Controllers;

public sealed record LxnsImportRequest(
    [property: JsonPropertyName("external_id")] string? ExternalId,
    [property: JsonPropertyName("personal_token")] string? PersonalToken);

/// <summary>Imports bot-held Lxns personal keys for users already bound to the calling app.</summary>
[ApiController]
public sealed class LinkImportController(
    ProberDbContext context,
    LxnsImportService imports) : ControllerBase
{
    [HttpPost("/links/lxns/import")]
    [RequireScope(Scope.RecordsWrite)]
    public async Task<IActionResult> Import([FromBody] LxnsImportRequest request,
        CancellationToken cancellationToken)
    {
        AccessTokenInfo caller = BearerAuthService.Require(HttpContext);
        if (caller.App is null)
        {
            throw ApiErrors.Forbidden("Import requires an app token, not a personal token.");
        }

        if (string.IsNullOrWhiteSpace(request.ExternalId) || string.IsNullOrWhiteSpace(request.PersonalToken))
        {
            throw ApiErrors.InvalidArgument("external_id and personal_token are required.");
        }

        string reference = UserDirectory.RefFor(caller.App.ClientId, request.ExternalId);
        PersistenceAuthorization? authorization = await context.Authorizations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.AppId == caller.App.Id && x.SubjectRef == reference &&
                x.RevokedAt == null, cancellationToken);
        if (authorization is null)
        {
            throw ApiErrors.NotFound("external_id is not bound to this app.");
        }

        LxnsImportOutcome outcome;
        try
        {
            outcome = await imports.ImportAsync(authorization.UserId, request.PersonalToken, cancellationToken);
        }
        catch (LxnsApiException exception) when (exception.Kind is LxnsApiError.Unauthorized
                                                     or LxnsApiError.Forbidden or LxnsApiError.PermissionDisabled)
        {
            throw ApiErrors.InvalidArgument($"The personal token was rejected: {exception.Message}");
        }
        catch (LxnsApiException exception)
        {
            throw ApiErrors.UpstreamError(exception.Message);
        }

        return new JsonResult(new
        {
            imported = outcome.Imported,
            reason = outcome.Reason,
            subject = outcome.Subject,
            state = outcome.State.ToString(),
        });
    }
}
