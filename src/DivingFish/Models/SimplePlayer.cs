using System.Text.Json.Serialization;

namespace Lemonkuma.Prober.DivingFish.Models;

public class SimplePlayer
{
    [JsonPropertyName("ra")]
    public required int DXRating { get; init; }

    [JsonPropertyName("username")]
    public required string AccountName { get; init; }
}
