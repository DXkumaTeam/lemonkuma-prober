using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;

namespace Lemonkuma.Prober.Authorization.Server;

/// <summary>Takes the client from Basic auth or the form and enforces the deployment-kind rules.</summary>
public sealed class ClientAuthenticator(ProberDbContext context)
{
    public async Task<App> AuthenticateAsync(HttpRequest request, IFormCollection form,
        CancellationToken cancellationToken = default)
    {
        string? clientId = form["client_id"];
        string? clientSecret = form["client_secret"];

        string? header = request.Headers.Authorization.ToString();
        if (header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            (clientId, clientSecret) = DecodeBasic(header["Basic ".Length..]);
        }

        if (string.IsNullOrEmpty(clientId))
        {
            throw OAuthException.InvalidClient("No client_id was supplied.");
        }

        App? app = await context.Apps
            .Include(x => x.Scopes)
            .SingleOrDefaultAsync(x => x.ClientId == clientId, cancellationToken)
            ?? throw OAuthException.InvalidClient("Unknown client.");

        if (app.DeploymentKind == DeploymentKind.Public)
        {
            if (!string.IsNullOrEmpty(clientSecret))
            {
                throw OAuthException.InvalidClient("A public client must not send a secret.");
            }

            return app;
        }

        if (string.IsNullOrEmpty(clientSecret))
        {
            throw OAuthException.InvalidClient("The client is confidential and needs a secret.");
        }

        byte[] expected = Encoding.UTF8.GetBytes(app.ClientSecretHash);
        byte[] actual = Encoding.UTF8.GetBytes(TokenHasher.Hash(clientSecret));
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            throw OAuthException.InvalidClient("The client secret does not match.");
        }

        return app;
    }

    private static (string? Id, string? Secret) DecodeBasic(string encoded)
    {
        try
        {
            string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
            int colon = decoded.IndexOf(':');
            return colon < 0 ? (null, null) : (decoded[..colon], decoded[(colon + 1)..]);
        }
        catch (FormatException)
        {
            return (null, null);
        }
    }

    public static string Basic(string clientId, string secret) =>
        "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}"));
}
