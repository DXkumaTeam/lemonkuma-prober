using System.Text.Json.Serialization;
using TitleColor = Lemonkuma.Prober.Common.TitleColor;

namespace Lemonkuma.Prober.Lxns.Models;

public abstract record Collection
{
    [JsonPropertyName("id")]
    public required int Id { get; init; }

    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("required")]
    public List<CollectionRequired>? Required { get; init; }

    /// <summary>The path segment of the asset URL; each subtype owns its kind.</summary>
    protected abstract string AssetKind { get; }

    /// <summary>
    /// Asset URL derived from the documented base (<c>https://assets2.lxns.net/maimai</c>); the
    /// official site's collection renderer calls <c>{base}/{kind}/{id}.png</c> for every kind. The
    /// docs carry no path table and many ids have no asset (probed 2026-12-11: icon/plate/frame 1
    /// are 200 while trophy/{1,2,3,10,100,1000,5000,10000,200000,300022} are 404), so callers must
    /// tolerate a missing image.
    /// </summary>
    protected string AssetUrl() => $"https://assets2.lxns.net/maimai/{AssetKind}/{Id}.png";
}

public record Title : Collection
{
    protected override string AssetKind => "trophy";

    [JsonPropertyName("color")]
    public required TitleColor Color { get; init; }
}

public record Icon : Collection
{
    protected override string AssetKind => "icon";

    [JsonIgnore]
    public string Url => field ??= AssetUrl();

    [JsonPropertyName("genre")]
    public required string Genre { get; init; }
}

public record NamePlate : Collection
{
    protected override string AssetKind => "plate";

    [JsonIgnore]
    public string Url => field ??= AssetUrl();

    [JsonPropertyName("genre")]
    public required string Genre { get; init; }
}

public record Frame : Collection
{
    protected override string AssetKind => "frame";

    [JsonIgnore]
    public string Url => field ??= AssetUrl();

    [JsonPropertyName("genre")]
    public required string Genre { get; init; }
}

public record Trophy : Collection
{
    protected override string AssetKind => "trophy";

    [JsonIgnore]
    public string Url => field ??= AssetUrl();

    [JsonPropertyName("genre")]
    public required string Genre { get; init; }

    // Documented title-only fields; both are nullable. The wire spells the colors capitalized.
    [JsonPropertyName("color")]
    public TitleColor? Color { get; init; }

    [JsonPropertyName("release_date")]
    public string? ReleaseDate { get; init; }
}
