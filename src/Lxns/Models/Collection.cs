using System.Text.Json.Serialization;
using CommonTitleColorEnum = Lemonkuma.Prober.Common.TitleColor;

namespace Lemonkuma.Prober.Lxns.Models;

public record Collection
{
    [JsonPropertyName("id")]
    public required int Id { get; init; }

    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("required")]
    public List<CollectionRequired>? Required { get; init; }

    /// <summary>
    /// Asset URL derived from the documented base (<c>https://assets2.lxns.net/maimai</c>); the
    /// official site itself renders <c>{base}/{kind}/{id}.png</c>. Not every id has an asset.
    /// </summary>
    protected string AssetUrl(string kind) => $"https://assets2.lxns.net/maimai/{kind}/{Id}.png";
}

public record Title : Collection
{
    [JsonPropertyName("color")]
    public required CommonTitleColorEnum Color { get; init; }
}

public record Icon : Collection
{
    [JsonIgnore]
    public string Url => field ??= AssetUrl("icon");

    [JsonPropertyName("genre")]
    public required string Genre { get; init; }
}

public record NamePlate : Collection
{
    [JsonIgnore]
    public string Url => field ??= AssetUrl("plate");

    [JsonPropertyName("genre")]
    public required string Genre { get; init; }
}

public record Frame : Collection
{
    [JsonIgnore]
    public string Url => field ??= AssetUrl("frame");

    [JsonPropertyName("genre")]
    public required string Genre { get; init; }
}

public record Trophy : Collection
{
    [JsonIgnore]
    public string Url => field ??= AssetUrl("trophy");

    [JsonPropertyName("genre")]
    public required string Genre { get; init; }

    // Documented title-only fields; both are nullable. The wire spells the colors capitalized.
    [JsonPropertyName("color")]
    public CommonTitleColorEnum? Color { get; init; }

    [JsonPropertyName("release_date")]
    public string? ReleaseDate { get; init; }
}
