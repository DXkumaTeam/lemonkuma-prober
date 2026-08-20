using System.Text.Json.Serialization;

namespace Lemonkuma.Prober.Common;

[JsonConverter(typeof(JsonStringEnumConverter<ProberType>))]
public enum ProberType
{
    [JsonStringEnumMemberName("lxns")]
    Lxns,

    [JsonStringEnumMemberName("diving-fish")]
    DivingFish
}
