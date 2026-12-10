using Lemonkuma.Prober.Persistence;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.Security.Cryptography;

namespace Lemonkuma.Prober.Authorization.Server;

public sealed record DeviceCodeCreation(DeviceCode Row, string DeviceCode, string VerificationUri,
    string VerificationUriComplete);

public sealed class DeviceCodeService(TimeProvider time, IOptions<OAuthOptions> options)
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public DeviceCodeCreation Create(App app, IReadOnlyList<Scope> scopes, string verificationUri,
        string? bindingLabel, string? subjectRef)
    {
        string deviceCode = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        string userCode = NewUserCode();
        DeviceCode row = new()
        {
            DeviceCodeHash = TokenHasher.Hash(deviceCode),
            UserCode = userCode,
            App = app,
            Scope = ScopeWire.Canonicalize(scopes),
            BindingLabel = bindingLabel,
            SubjectRef = subjectRef,
            Interval = options.Value.DeviceIntervalSeconds,
            ExpiresAt = time.GetUtcNow() + options.Value.DeviceCodeLifetime,
        };

        return new(row, deviceCode, verificationUri,
            $"{verificationUri}?user_code={Uri.EscapeDataString(userCode)}");
    }

    private static string NewUserCode()
    {
        Span<char> chars = stackalloc char[9];
        for (int i = 0; i < 8; i++)
        {
            chars[i < 4 ? i : i + 1] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        chars[4] = '-';
        return new(chars);
    }
}
