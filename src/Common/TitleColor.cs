using System.Text.Json.Serialization;

namespace Lemonkuma.Prober.Common;

[JsonConverter(typeof(CaseInsensitiveEnumConverter<TitleColor>))]
public enum TitleColor
{
    [JsonStringEnumMemberName("normal")]
    Normal,

    [JsonStringEnumMemberName("bronze")]
    Bronze,

    [JsonStringEnumMemberName("silver")]
    Silver,

    [JsonStringEnumMemberName("gold")]
    Gold,

    [JsonStringEnumMemberName("rainbow")]
    Rainbow
}
