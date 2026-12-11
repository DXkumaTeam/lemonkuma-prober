using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lemonkuma.Prober.Common;

/// <summary>
/// Reads enum values case-insensitively (DivingFish spells them lower-case, Lxns capitalized) and
/// writes the canonical <see cref="JsonStringEnumMemberNameAttribute"/> spelling when one is set.
/// </summary>
public sealed class CaseInsensitiveEnumConverter<TEnum> : JsonConverter<TEnum> where TEnum : struct, Enum
{
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? text = reader.GetString();
        if (text is null || !Enum.TryParse(text, ignoreCase: true, out TEnum value) || !Enum.IsDefined(value))
        {
            throw new JsonException($"Unknown {typeof(TEnum).Name} value '{text}'.");
        }

        return value;
    }

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        string? canonical = typeof(TEnum).GetField(value.ToString())
            ?.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()?.Name;
        writer.WriteStringValue(canonical ?? value.ToString());
    }
}
