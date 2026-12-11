namespace Lemonkuma.Prober.DivingFish.Models;

/// <summary>
/// One numeric filter: an exact value, a closed/open range, or a comma list. Values stay strings
/// so the caller controls their formatting (levels can be fractional). Ranges use <c>..</c>.
/// </summary>
public sealed class NumberFilter
{
    private NumberFilter(string? exact, string? min, string? max, IReadOnlyList<string>? set)
    {
        Exact = exact;
        Min = min;
        Max = max;
        Set = set;
    }

    public string? Exact { get; }
    public string? Min { get; }
    public string? Max { get; }
    public IReadOnlyList<string>? Set { get; }

    public static NumberFilter Equal(string value) => new(value, null, null, null);

    public static NumberFilter Between(string min, string max) => new(null, min, max, null);

    public static NumberFilter AtLeast(string min) => new(null, min, null, null);

    public static NumberFilter AtMost(string max) => new(null, null, max, null);

    public static NumberFilter AnyOf(params string[] values) => new(null, null, null, values);

    internal string ToWire() => Set is { Count: > 0 }
        ? string.Join(",", Set)
        : Exact is not null
            ? Exact
            : Min is not null && Max is not null
                ? $"{Min}..{Max}"
                : Min is not null
                    ? $"{Min}.."
                    : Max is not null
                        ? $"..{Max}"
                        : throw new InvalidOperationException("NumberFilter has no constraint.");
}

/// <summary>
/// Server-side filters for <c>GET /player/records</c>; unset properties are omitted. Client-only for
/// now: the data session does not pass a filter through yet.
/// </summary>
public sealed class RecordFilter
{
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Genre { get; set; }
    public string? Charter { get; set; }
    public string? Version { get; set; }
    public string? ReleaseDate { get; set; }
    public string? Type { get; set; }
    public string? Level { get; set; }
    public string? LevelLabel { get; set; }
    public string? Rate { get; set; }
    public string? ComboFlag { get; set; }
    public string? SyncFlag { get; set; }

    public NumberFilter? SongId { get; set; }
    public NumberFilter? LevelIndex { get; set; }
    public NumberFilter? LevelValue { get; set; }
    public NumberFilter? Bpm { get; set; }
    public NumberFilter? Achievements { get; set; }
    public NumberFilter? DXScore { get; set; }
    public NumberFilter? DXRating { get; set; }

    public bool? IsNew { get; set; }

    /// <summary>Plate name; the backend expands it to a version set and intersects with Version.</summary>
    public string? Plate { get; set; }

    internal string ToQuery()
    {
        List<string> parts = [];
        Add(parts, "title", Title);
        Add(parts, "artist", Artist);
        Add(parts, "genre", Genre);
        Add(parts, "charter", Charter);
        Add(parts, "version", Version);
        Add(parts, "release_date", ReleaseDate);
        Add(parts, "type", Type);
        Add(parts, "level", Level);
        Add(parts, "level_label", LevelLabel);
        Add(parts, "rate", Rate);
        Add(parts, "fc", ComboFlag);
        Add(parts, "fs", SyncFlag);
        Add(parts, "song_id", SongId?.ToWire());
        Add(parts, "level_index", LevelIndex?.ToWire());
        Add(parts, "ds", LevelValue?.ToWire());
        Add(parts, "bpm", Bpm?.ToWire());
        Add(parts, "achievements", Achievements?.ToWire());
        Add(parts, "dxScore", DXScore?.ToWire());
        Add(parts, "ra", DXRating?.ToWire());
        if (IsNew is { } isNew)
        {
            Add(parts, "is_new", isNew ? "true" : "false");
        }

        Add(parts, "plate", Plate);
        return parts.Count == 0 ? "" : "?" + string.Join("&", parts);
    }

    private static void Add(List<string> parts, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            parts.Add($"{key}={Uri.EscapeDataString(value)}");
        }
    }
}
