using Lemonkuma.Prober.Common;
using Lemonkuma.Utils;
using System.Text.Json;
using CommonRecord = Lemonkuma.Prober.Common.Record;

namespace Lemonkuma.Prober.Sync;

/// <summary>Serialises the full common record into the payload column; later endpoints rebuild from it.</summary>
public static class RecordPayload
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new FractionJsonConverter() },
    };

    public static string Serialize(CommonRecord record) => JsonSerializer.Serialize(record, Options);

    public static CommonRecord? Deserialize(string json) => JsonSerializer.Deserialize<CommonRecord>(json, Options);
}
