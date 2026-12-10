using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Lemonkuma.Prober.Authorization.Server;

/// <summary>Keeps one active RS256 key, rotates it, and publishes every non-expired public key.</summary>
public sealed class SigningKeyService(
    ProberDbContext context,
    SecretProtector protector,
    TimeProvider time,
    IOptions<OAuthOptions> options)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly ConcurrentDictionary<string, RSA> _privateKeys = new();

    public async Task<(string Kid, SigningCredentials Credentials)> GetSigningAsync(
        CancellationToken cancellationToken = default)
    {
        SigningKey key = await EnsureActiveAsync(cancellationToken);
        RSA rsa = _privateKeys.GetOrAdd(key.Kid, _ =>
        {
            RSA privateKey = RSA.Create();
            privateKey.ImportFromPem(protector.Unprotect(key.ProtectedPrivateKey));
            return privateKey;
        });

        return (key.Kid, new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = key.Kid },
            SecurityAlgorithms.RsaSha256));
    }

    public async Task<string> GetJwksJsonAsync(CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = time.GetUtcNow();
        List<SigningKey> keys = (await context.SigningKeys.ToListAsync(cancellationToken))
            .Where(x => x.NotAfter == null || x.NotAfter > now)
            .OrderByDescending(x => x.CreatedAt)
            .ToList();

        object payload = new
        {
            keys = keys.Select(key =>
            {
                using RSA rsa = RSA.Create();
                rsa.ImportFromPem(key.PublicKey);
                RSAParameters parameters = rsa.ExportParameters(false);
                return new
                {
                    kty = "RSA",
                    use = "sig",
                    alg = "RS256",
                    kid = key.Kid,
                    n = Base64UrlEncoder.Encode(parameters.Modulus),
                    e = Base64UrlEncoder.Encode(parameters.Exponent),
                };
            }).ToList(),
        };

        return System.Text.Json.JsonSerializer.Serialize(payload);
    }

    private async Task<SigningKey> EnsureActiveAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        SigningKey? active = (await context.SigningKeys
                .Where(x => x.RetiredAt == null)
                .ToListAsync(cancellationToken))
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefault();

        if (active is not null && now - active.CreatedAt < options.Value.KeyRotationAge)
        {
            return active;
        }

        await Gate.WaitAsync(cancellationToken);
        try
        {
            active = (await context.SigningKeys
                    .Where(x => x.RetiredAt == null)
                    .ToListAsync(cancellationToken))
                .OrderByDescending(x => x.CreatedAt)
                .FirstOrDefault();

            if (active is not null && time.GetUtcNow() - active.CreatedAt < options.Value.KeyRotationAge)
            {
                return active;
            }

            now = time.GetUtcNow();
            if (active is not null)
            {
                active.RetiredAt = now;
                active.NotAfter = now + options.Value.KeyRetention;
                _privateKeys.TryRemove(active.Kid, out _);
            }

            RSA rsa = RSA.Create(2048);
            SigningKey key = new()
            {
                Kid = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(12)),
                ProtectedPrivateKey = protector.Protect(rsa.ExportPkcs8PrivateKeyPem()),
                PublicKey = rsa.ExportSubjectPublicKeyInfoPem(),
                CreatedAt = now,
            };
            _privateKeys[key.Kid] = rsa;

            context.SigningKeys.Add(key);
            List<SigningKey> expired = (await context.SigningKeys.ToListAsync(cancellationToken))
                .Where(x => x.NotAfter != null && x.NotAfter < now - options.Value.KeyRetention)
                .ToList();
            context.SigningKeys.RemoveRange(expired);
            await context.SaveChangesAsync(cancellationToken);
            return key;
        }
        finally
        {
            Gate.Release();
        }
    }
}
