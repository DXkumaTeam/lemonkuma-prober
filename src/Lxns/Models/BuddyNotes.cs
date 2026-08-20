using System.Text.Json.Serialization;
using CommonNotes = Lemonkuma.Prober.Common.Notes;

namespace Lemonkuma.Prober.Lxns.Models;

public record BuddyNotes
{
    [JsonPropertyName("left")]
    public required CommonNotes Player1 { get; init; }

    [JsonPropertyName("right")]
    public required CommonNotes Player2 { get; init; }
}
