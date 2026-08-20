using Lemonkuma.Utils;
using System.Text.Json.Serialization;
using CommonNotes = Lemonkuma.Prober.Common.Notes;

namespace Lemonkuma.Prober.Lxns.Models;

public record UtageChart : Chart
{
    [JsonPropertyName("kanji")]
    public required string Kanji { get; init; }

    [JsonPropertyName("description")]
    public required string Description { get; init; }

    [JsonPropertyName("is_buddy")]
    public required bool IsBuddy { get; init; }

    [JsonPropertyName("notes")]
    public new Union<CommonNotes, BuddyNotes>? Notes { get; init; }
}
