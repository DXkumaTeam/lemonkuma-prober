using System.Text.Json.Serialization;
using CommonClassRankEnum = Lemonkuma.Prober.Common.ClassRank;
using CommonGradeRankEnum = Lemonkuma.Prober.Common.GradeRank;
using CommonPlayer = Lemonkuma.Prober.Common.User;
using CommonProberTypeEnum = Lemonkuma.Prober.Common.ProberType;
using CommonTitleColorEnum = Lemonkuma.Prober.Common.TitleColor;

namespace Lemonkuma.Prober.DivingFish.Models;

public record PlayerData
{
    [JsonPropertyName("additional_rating")]
    public required CommonGradeRankEnum GradeRank { get; init; }

    [JsonPropertyName("nickname")]
    public required string Name { get; init; }

    [JsonPropertyName("plate")]
    public required string PlateName { get; init; }

    [JsonPropertyName("rating")]
    public required int DXRating { get; init; }

    [JsonPropertyName("records")]
    public required List<Record> Records { get; init; }

    /// <summary>Echo of the filters that took effect; absent when the request was unfiltered.</summary>
    [JsonPropertyName("filters")]
    public System.Text.Json.JsonElement? Filters { get; init; }

    [JsonPropertyName("username")]
    public required string AccountName { get; init; }

    public static implicit operator CommonPlayer(PlayerData player) =>
        new()
        {
            Prober = CommonProberTypeEnum.DivingFish,
            Name = player.Name,
            DXRating = player.DXRating,
            TitleColor = CommonTitleColorEnum.Normal,
            Title = "なかよしmai友～！",
            ClassRank = CommonClassRankEnum.B5,
            GradeRank = player.GradeRank,
            IconId = 458001,
            FrameId = 558001,
            PlateId = 458001
        };
}
